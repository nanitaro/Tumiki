// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Text.Json.Nodes;
using Tumiki.Audio.Engine;
using Tumiki.Core.Graph;
using Tumiki.Audio.Resources;

namespace Tumiki.Audio.Nodes;

/// <summary>
/// アルペジエーター。押している音を、テンポに合わせて 1 つずつ順に鳴らす。拍の位置は、メトロノームと同じく、
/// トランスポートの位置からサンプル単位で求める (止まっているときは、自分の位置をテンポどおりに進めて、鳴らし続ける)。
/// ノート以外のメッセージ (CC、ピッチベンドなど) は、そのまま通す。
/// </summary>
public sealed class MidiArpeggiatorNode : IPanicAwareNode
{
    public const string TypeId = "util.midi.arp";

    /// <summary>1 ステップの長さ (4 分音符を 1 とする)。番号は、設定の rate。</summary>
    public static readonly double[] StepBeats = [1.0, 0.5, 1.0 / 3, 0.25, 1.0 / 6, 0.125];

    public static readonly string[] RateNames = ["1/4", "1/8", Strings.Arp_Rate8T, "1/16", Strings.Arp_Rate16T, "1/32"];

    public static readonly string[] PatternNames = [Strings.Arp_PatternUp, Strings.Arp_PatternDown, Strings.Arp_PatternUpDown, Strings.Arp_PatternRandom, Strings.Arp_PatternPlayed];

    const int MaxHeld = 16;
    const int MaxCycle = MaxHeld * 4;

    int _rate = 3;
    int _pattern;
    int _octaves = 1;
    double _gate = 0.8;
    int _latch;
    int _channel;
    int _panic;

    // ---- オーディオスレッドだけが使う状態 ----

    /// <summary>押している音 (押した順)。</summary>
    readonly byte[] _heldNote = new byte[MaxHeld];
    readonly byte[] _heldChannel = new byte[MaxHeld];
    readonly byte[] _heldVelocity = new byte[MaxHeld];
    int _heldCount;

    /// <summary>実際に指が鍵盤に触れている音の数 (ラッチで、離したあとも音を残すときに、新しく弾き始めたかを知るため)。</summary>
    int _physicalDown;

    /// <summary>鳴らす順 (パターンと音域で並べ替えたもの)。</summary>
    readonly int[] _cycleNote = new int[MaxCycle];
    readonly byte[] _cycleChannel = new byte[MaxCycle];
    readonly byte[] _cycleVelocity = new byte[MaxCycle];
    int _cycleCount;
    bool _dirty = true;
    int _index;
    bool _goingDown;
    uint _random = 2463534242;

    int _soundingNote = -1;
    int _soundingChannel;
    int _noteOffIn = -1;

    long _lastStep = long.MinValue;
    double _lastEndPpq = double.NegativeInfinity;
    double _freePpq;
    int _sampleRate = 48000;

    public MidiArpeggiatorNode(JsonObject settings) => Apply(settings);

    public IReadOnlyList<PortInfo> Ports { get; } = [PortInfo.MidiIn("in", "MIDI"), PortInfo.MidiOut("out", "MIDI")];

    void Apply(JsonObject settings)
    {
        Volatile.Write(ref _rate, Math.Clamp(NodeSettings.GetInt(settings, "rate", 3), 0, StepBeats.Length - 1));
        Volatile.Write(ref _pattern, Math.Clamp(NodeSettings.GetInt(settings, "pattern", 0), 0, PatternNames.Length - 1));
        Volatile.Write(ref _octaves, Math.Clamp(NodeSettings.GetInt(settings, "octaves", 1), 1, 4));
        Volatile.Write(ref _gate, Math.Clamp(NodeSettings.GetDouble(settings, "gate", 80), 10, 100) / 100.0);
        Volatile.Write(ref _latch, NodeSettings.GetBool(settings, "latch", false) ? 1 : 0);
        Volatile.Write(ref _channel, Math.Clamp(NodeSettings.GetInt(settings, "channel", 0), 0, 16));
    }

    public bool TryApplySettings(JsonObject settings)
    {
        Apply(settings);
        _dirty = true;
        return true;
    }

    /// <summary>エンジンを動かす前に呼ばれる (止めたあとのノートオフは来ないので、状態をすべて捨てる)。</summary>
    public void Prepare(EngineFormat format)
    {
        _sampleRate = format.SampleRate;
        Reset();
    }

    void Reset()
    {
        _heldCount = 0;
        _physicalDown = 0;
        _cycleCount = 0;
        _dirty = true;
        _index = 0;
        _goingDown = false;
        _soundingNote = -1;
        _noteOffIn = -1;
        _lastStep = long.MinValue;
        _lastEndPpq = double.NegativeInfinity;
    }

    /// <summary>パニック: 押している音を捨てて、鳴らしている音を止める (次のブロックの先頭で)。</summary>
    public void Panic() => Volatile.Write(ref _panic, 1);

    public void Process(ProcessContext context)
    {
        ProcessCore(context);
        // 前のブロックから続くノートオフと、このブロックの入力が混ざるので、時刻の順に並べる (VST2 は、並んだイベントを要求する)
        context.MidiOutputs[0].SortByOffset();
    }

    void ProcessCore(ProcessContext context)
    {
        var frames = context.Frames;
        var input = context.MidiInputs[0];
        var output = context.MidiOutputs[0];
        var channel = Volatile.Read(ref _channel);
        var latch = Volatile.Read(ref _latch) != 0;

        if (Interlocked.Exchange(ref _panic, 0) == 1)
        {
            _heldCount = 0;
            _physicalDown = 0;
            _dirty = true;
            EndNote(output, 0);
        }

        // 前のブロックから続く、ノートオフ
        if (_noteOffIn >= 0)
        {
            if (_noteOffIn < frames) EndNote(output, _noteOffIn);
            else _noteOffIn -= frames;
        }

        foreach (ref readonly var m in input.Messages)
        {
            if (!MidiNote.Matches(m, channel) || !(MidiNote.IsOn(m) || MidiNote.IsOff(m)))
            {
                output.AddFrom(input, m);
                continue;
            }
            if (MidiNote.IsOn(m)) NoteOn(m, latch);
            else NoteOff(m, latch);
            // 押している音がなくなったら、鳴らしている音を、すぐに止める
            if (_heldCount == 0) EndNote(output, m.Offset);
        }

        var tempo = context.Transport.Tempo;
        var ppqPerSample = tempo / 60.0 / _sampleRate;
        double startPpq;
        if (context.Transport.IsPlaying)
        {
            startPpq = context.Transport.PositionPpq;
        }
        else
        {
            startPpq = _freePpq;
            _freePpq += frames * ppqPerSample;
        }
        // 位置が戻ったら (巻き戻し、位置の移動)、鳴らしたステップの記録を消す
        if (startPpq < _lastEndPpq - 1e-6) _lastStep = long.MinValue;
        _lastEndPpq = startPpq + frames * ppqPerSample;

        if (_heldCount == 0) return;
        if (_dirty) BuildCycle();
        if (_cycleCount == 0) return;

        var stepPpq = StepBeats[Volatile.Read(ref _rate)];
        var gateSamples = Math.Max(1, (int)Math.Round(Volatile.Read(ref _gate) * stepPpq / ppqPerSample));
        for (var step = (long)Math.Ceiling(startPpq / stepPpq - 1e-6); ; step++)
        {
            var offset = (long)Math.Round((step * stepPpq - startPpq) / ppqPerSample);
            if (offset >= frames) break;
            if (step <= _lastStep) continue;
            _lastStep = step;
            PlayStep(output, (int)Math.Clamp(offset, 0, frames - 1), frames, gateSamples);
        }
    }

    void NoteOn(in MidiMessage m, bool latch)
    {
        // ラッチで音を残しているときに、新しく弾き始めたら、残していた音は捨てて、弾き直す
        if (latch && _physicalDown == 0) _heldCount = 0;
        _physicalDown++;
        RemoveHeld(m.Channel, m.Data1);
        if (_heldCount == MaxHeld) RemoveAt(0);
        _heldNote[_heldCount] = m.Data1;
        _heldChannel[_heldCount] = (byte)m.Channel;
        _heldVelocity[_heldCount] = m.Data2;
        _heldCount++;
        _dirty = true;
    }

    void NoteOff(in MidiMessage m, bool latch)
    {
        _physicalDown = Math.Max(0, _physicalDown - 1);
        if (latch) return; // ラッチ: 離しても、音は残す
        RemoveHeld(m.Channel, m.Data1);
    }

    void RemoveHeld(int channel, int note)
    {
        for (int i = 0; i < _heldCount; i++)
        {
            if (_heldNote[i] != note || _heldChannel[i] != channel) continue;
            RemoveAt(i);
            return;
        }
    }

    void RemoveAt(int index)
    {
        for (int i = index; i < _heldCount - 1; i++)
        {
            _heldNote[i] = _heldNote[i + 1];
            _heldChannel[i] = _heldChannel[i + 1];
            _heldVelocity[i] = _heldVelocity[i + 1];
        }
        _heldCount--;
        _dirty = true;
    }

    /// <summary>押している音から、鳴らす順 (パターンと音域で並べたもの) を作る。</summary>
    void BuildCycle()
    {
        _dirty = false;
        var pattern = Volatile.Read(ref _pattern);
        var octaves = Volatile.Read(ref _octaves);

        // 音の高さの順の並び (番号)。押した順のときは、押した順のまま
        Span<int> order = stackalloc int[MaxHeld];
        for (int i = 0; i < _heldCount; i++) order[i] = i;
        if (pattern != 4)
        {
            // 挿入ソート (メモリを確保しない。数は 16 まで)
            for (int i = 1; i < _heldCount; i++)
            {
                var value = order[i];
                var j = i - 1;
                while (j >= 0 && _heldNote[order[j]] > _heldNote[value])
                {
                    order[j + 1] = order[j];
                    j--;
                }
                order[j + 1] = value;
            }
        }

        // 上へ (または押した順) の並びを、音域の分だけ作る
        var count = 0;
        for (int o = 0; o < octaves; o++)
        {
            for (int i = 0; i < _heldCount; i++)
            {
                var held = order[i];
                var note = _heldNote[held] + 12 * o;
                if (note > 127 || count == MaxCycle) continue;
                _cycleNote[count] = note;
                _cycleChannel[count] = _heldChannel[held];
                _cycleVelocity[count] = _heldVelocity[held];
                count++;
            }
        }

        if (pattern == 1)
        {
            // 下へ: 並びを逆にする (チャンネルとベロシティも、音と同じ順に)
            Array.Reverse(_cycleNote, 0, count);
            Array.Reverse(_cycleChannel, 0, count);
            Array.Reverse(_cycleVelocity, 0, count);
        }
        _cycleCount = count;
        _goingDown = false;
        if (_index >= count) _index = 0;
    }

    void PlayStep(MidiBuffer output, int offset, int frames, int gateSamples)
    {
        int slot;
        var pattern = Volatile.Read(ref _pattern);
        if (pattern == 3)
        {
            _random ^= _random << 13;
            _random ^= _random >> 17;
            _random ^= _random << 5;
            slot = (int)(_random % (uint)_cycleCount);
        }
        else if (pattern == 2 && _cycleCount > 1)
        {
            // 上下: 端の音を 2 回鳴らさずに、上がって、下がる (3 つなら 0 1 2 1 0 1 2 …)
            slot = _index;
            if (!_goingDown)
            {
                if (_index >= _cycleCount - 1) { _goingDown = true; _index = _cycleCount - 2; }
                else _index++;
            }
            else
            {
                if (_index <= 0) { _goingDown = false; _index = 1; }
                else _index--;
            }
        }
        else
        {
            slot = _index % _cycleCount;
            _index = (slot + 1) % _cycleCount;
        }

        // 前の音がまだ鳴っていれば (ゲートが 100% のとき)、先に止める
        EndNote(output, offset);
        var note = _cycleNote[slot];
        output.Add(new MidiMessage(offset, (byte)(0x90 | _cycleChannel[slot]), (byte)note, _cycleVelocity[slot]));
        _soundingNote = note;
        _soundingChannel = _cycleChannel[slot];
        var off = offset + gateSamples;
        if (off < frames) EndNote(output, off);
        else _noteOffIn = off - frames;
    }

    /// <summary>鳴らしている音があれば、そのノートオフを offset に入れる。</summary>
    void EndNote(MidiBuffer output, int offset)
    {
        _noteOffIn = -1;
        if (_soundingNote < 0) return;
        output.Add(new MidiMessage(offset, (byte)(0x80 | _soundingChannel), (byte)_soundingNote, 0));
        _soundingNote = -1;
    }

    public void Dispose() { }
}
