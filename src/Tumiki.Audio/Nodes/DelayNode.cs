// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Numerics;
using System.Text.Json.Nodes;
using Tumiki.Audio.Engine;
using Tumiki.Core.Graph;

namespace Tumiki.Audio.Nodes;

/// <summary>
/// タイミング調整。音と MIDI を、決めた時間 (ms またはサンプル) だけ遅らせる。経路どうしの時間合わせや、わざと遅らせるために使う。
/// 遅延補償 (PDC) には知らせない (ILatencyNode にしない)。知らせると、並んだ経路も同じだけ遅らされて、ずらす意味がなくなるため。
/// </summary>
public sealed class DelayNode : IPanicAwareNode, ILargeMemoryNode
{
    public const string TypeId = "util.delay";

    /// <summary>遅れの上限 (秒)。</summary>
    public const double MaxSeconds = 10;

    /// <summary>MIDI のポート数の上限。</summary>
    public const int MaxMidiPorts = 16;

    public const string UnitMs = "ms";
    public const string UnitSamples = "samples";

    /// <summary>遅れを変えたときに、古い位置と新しい位置を混ぜる長さ (秒)。ぶつ切りのノイズを防ぐ。</summary>
    const double FadeSeconds = 0.01;

    readonly int _channels;
    readonly MidiLane[] _lanes;
    bool _unitIsMs;
    double _delayMs;
    int _delaySamples;

    /// <summary>今の設定とサンプルレートから求めた遅れ (サンプル)。画面スレッドが書き、オーディオスレッドがブロックの先頭で読む。</summary>
    int _target;
    int _panic;
    int _sampleRate;
    int _maxFrames;
    bool _prepared;

    // ---- 音 (オーディオスレッドだけが使う。確保は Prepare だけ) ----

    float[][] _rings = [];
    int _mask;
    int _write;

    /// <summary>今使っている遅れ。</summary>
    int _current;

    /// <summary>クロスフェードの元の遅れと、進み具合。_fadePos が _fadeLength 以上なら、混ぜていない。</summary>
    int _fadeFrom;
    int _fadePos;
    int _fadeLength = 1;

    /// <summary>処理したサンプル数 (MIDI の時刻。全ポートで共通)。</summary>
    long _clock;

    public DelayNode(JsonObject settings)
    {
        _channels = ChannelsOf(settings);
        var midiPorts = MidiPortsOf(settings);
        _lanes = Enumerable.Range(0, midiPorts).Select(_ => new MidiLane()).ToArray();
        _sampleRate = NodeFactoryContext.SampleRate > 0 ? NodeFactoryContext.SampleRate : 48000;
        ReadSettings(settings);
        _target = _current = Resolve();
        // ID はノードの中で重ならないようにする。1 本目は保存ファイルの互換のため midi / midiout、2 本目からは番号を付ける (Vst3Node と同じ)
        string MidiName(int i) => midiPorts == 1 ? "MIDI" : $"MIDI {i + 1}";
        string Suffix(int i) => i == 0 ? "" : $"{i + 1}";
        Ports =
        [
            .. Enumerable.Range(0, _channels).Select(i => PortInfo.AudioIn($"in{i + 1}", $"{i + 1}")),
            .. Enumerable.Range(0, midiPorts).Select(i => PortInfo.MidiIn($"midi{Suffix(i)}", MidiName(i))),
            .. Enumerable.Range(0, _channels).Select(i => PortInfo.AudioOut($"out{i + 1}", $"{i + 1}")),
            .. Enumerable.Range(0, midiPorts).Select(i => PortInfo.MidiOut($"midiout{Suffix(i)}", MidiName(i))),
        ];
    }

    public IReadOnlyList<PortInfo> Ports { get; }

    /// <summary>MIDI の FIFO や SysEx の領域があふれて捨てたメッセージの数 (全ポートの合計。診断用)。</summary>
    public int DroppedMidi => _lanes.Sum(l => l.Dropped);

    static int ChannelsOf(JsonObject settings) => Math.Clamp(NodeSettings.GetInt(settings, "channels", 2), 1, 32);

    static int MidiPortsOf(JsonObject settings) => Math.Clamp(NodeSettings.GetInt(settings, "midiPorts", 1), 0, MaxMidiPorts);

    /// <summary>設定から、サンプルレート sampleRate での遅れ (サンプル) を求める。上限で切る。設定欄の換算表示にも使う。</summary>
    public static int ResolveSamples(JsonObject settings, int sampleRate) =>
        Resolve(IsMs(settings), NodeSettings.GetDouble(settings, "delayMs", 0), NodeSettings.GetInt(settings, "delaySamples", 0), sampleRate);

    /// <summary>単位が ms か (既定は ms)。</summary>
    public static bool IsMs(JsonObject settings) => NodeSettings.Get<string>(settings, "unit") != UnitSamples;

    static int Resolve(bool unitIsMs, double delayMs, int delaySamples, int sampleRate)
    {
        var max = (int)(MaxSeconds * sampleRate);
        var samples = unitIsMs ? Math.Round(Math.Clamp(delayMs, 0, MaxSeconds * 1000) * sampleRate / 1000) : delaySamples;
        return (int)Math.Clamp(samples, 0, max);
    }

    int Resolve() => Resolve(_unitIsMs, _delayMs, _delaySamples, _sampleRate);

    void ReadSettings(JsonObject settings)
    {
        _unitIsMs = IsMs(settings);
        _delayMs = NodeSettings.GetDouble(settings, "delayMs", 0);
        _delaySamples = NodeSettings.GetInt(settings, "delaySamples", 0);
    }

    public bool TryApplySettings(JsonObject settings)
    {
        // ポートが変わるときは作り直す
        if (ChannelsOf(settings) != _channels || MidiPortsOf(settings) != _lanes.Length) return false;
        ReadSettings(settings);
        var target = Resolve();
        // リングに収まらない遅れは、作り直して (Prepare で) 確保し直す。オーディオスレッドでは確保しないため
        if (_prepared && target + _maxFrames >= _mask + 1) return false;
        Volatile.Write(ref _target, target);
        return true;
    }

    /// <summary>エンジンを動かす前に呼ばれる。リングを確保し直し、溜まっていた音と MIDI を捨てる (止めている間のノートオフは来ないため)。</summary>
    public void Prepare(EngineFormat format)
    {
        _sampleRate = format.SampleRate;
        _maxFrames = format.MaxFrames;
        var target = Resolve();
        // 1 秒以下の範囲で遅れを変えても作り直さないよう、最低 1 秒分を持つ
        var capacity = (int)BitOperations.RoundUpToPowerOf2((uint)Math.Max(target + _maxFrames + 1, _sampleRate));
        if (_rings.Length != _channels || _rings[0].Length != capacity)
            _rings = Enumerable.Range(0, _channels).Select(_ => new float[capacity]).ToArray();
        else
            foreach (var ring in _rings) Array.Clear(ring);
        _mask = capacity - 1;
        _write = 0;
        _target = _current = _fadeFrom = target;
        _fadeLength = Math.Max(1, (int)(FadeSeconds * _sampleRate));
        _fadePos = _fadeLength;
        foreach (var lane in _lanes) lane.Reset();
        _clock = 0;
        _panic = 0;
        _prepared = true;
    }

    /// <summary>パニック: 溜まっている音と MIDI を捨てて、出したままのノートオンを止める (次のブロックの先頭で)。</summary>
    public void Panic() => Volatile.Write(ref _panic, 1);

    public void Process(ProcessContext context)
    {
        var frames = context.Frames;
        if (Interlocked.Exchange(ref _panic, 0) == 1)
        {
            foreach (var ring in _rings) Array.Clear(ring);
            for (int i = 0; i < _lanes.Length; i++)
            {
                _lanes[i].Clear();
                _lanes[i].ReleaseSounding(context.MidiOutputs[i]);
            }
        }

        var target = Volatile.Read(ref _target);
        // 混ぜている間に変わった分は、混ぜ終わってから次のブロックで反映する
        if (target != _current && _fadePos >= _fadeLength)
        {
            _fadeFrom = _current;
            _current = target;
            _fadePos = 0;
        }
        ProcessAudio(context, frames);
        for (int i = 0; i < _lanes.Length; i++) _lanes[i].Process(context.MidiInputs[i], context.MidiOutputs[i], _clock, frames, _current);
        _clock += frames;
    }

    void ProcessAudio(ProcessContext context, int frames)
    {
        var mask = _mask;
        var w0 = _write;
        var delay = _current;
        var from = _fadeFrom;
        var fadePos = _fadePos;
        var fadeLength = _fadeLength;
        for (int c = 0; c < _channels; c++)
        {
            var ring = _rings[c];
            var input = context.Input(c);
            var output = context.Output(c);
            for (int i = 0; i < frames; i++)
            {
                // 先に書いてから読むので、遅れ 0 は素通しになる
                var w = w0 + i;
                ring[w & mask] = input[i];
                var y = ring[(w - delay) & mask];
                var p = fadePos + i;
                if (p < fadeLength)
                {
                    var g = (float)p / fadeLength;
                    y = y * g + ring[(w - from) & mask] * (1 - g);
                }
                output[i] = y;
            }
        }
        _write = (w0 + frames) & mask;
        _fadePos = Math.Min(fadePos + frames, fadeLength);
    }

    public void Dispose() { }

    /// <summary>MIDI のポート 1 本分の遅延 (到着順の FIFO と、SysEx の本体のリング)。作るときに確保し、オーディオスレッドでは確保しない。</summary>
    sealed class MidiLane
    {
        const int Capacity = 4096;
        const int SysExBytes = 64 * 1024;

        readonly long[] _arrival = new long[Capacity];
        readonly MidiMessage[] _messages = new MidiMessage[Capacity];

        /// <summary>SysEx の本体の、バイトのリングの中の位置と長さ。_sysExSpan は、端で折り返したときの詰め物を含めた、解放する量。</summary>
        readonly int[] _sysExStart = new int[Capacity];
        readonly int[] _sysExLength = new int[Capacity];
        readonly int[] _sysExSpan = new int[Capacity];
        readonly byte[] _sysExBytes = new byte[SysExBytes];
        int _sysExWrite;
        int _sysExUsed;

        int _head;
        int _count;

        /// <summary>(チャンネル, 音) ごとの、出したノートオンの数。パニックのときに、ノートオフを出す。</summary>
        readonly short[] _sounding = new short[16 * 128];

        public int Dropped { get; private set; }

        public void Process(MidiBuffer input, MidiBuffer output, long clock, int frames, int delay)
        {
            foreach (ref readonly var m in input.Messages) Enqueue(input, m, clock);

            // 到着順のまま出す。遅れを短くしても、ノートオフがノートオンを追い越さない (詰まった分は、同じブロックにまとめて出る)
            var end = clock + frames;
            var lastOffset = 0;
            while (_count > 0 && output.Count < output.Capacity)
            {
                var due = _arrival[_head] + delay;
                if (due >= end) break;
                lastOffset = Math.Max(lastOffset, (int)Math.Max(0, due - clock));
                var m = _messages[_head];
                if (m.IsSysEx)
                {
                    if (!output.AddSysEx(lastOffset, _sysExBytes.AsSpan(_sysExStart[_head], _sysExLength[_head]))) Dropped++;
                    _sysExUsed -= _sysExSpan[_head];
                    if (_sysExUsed == 0) _sysExWrite = 0;
                }
                else
                {
                    output.Add(m with { Offset = lastOffset });
                    Track(m);
                }
                _head = (_head + 1) % Capacity;
                _count--;
            }
        }

        void Enqueue(MidiBuffer source, in MidiMessage m, long clock)
        {
            if (_count >= Capacity)
            {
                Dropped++;
                return;
            }
            var index = (_head + _count) % Capacity;
            if (m.IsSysEx)
            {
                var data = source.GetSysEx(m);
                if (!TryStoreSysEx(data, out var start, out var span))
                {
                    Dropped++;
                    return;
                }
                data.CopyTo(_sysExBytes.AsSpan(start));
                _sysExStart[index] = start;
                _sysExLength[index] = data.Length;
                _sysExSpan[index] = span;
            }
            _arrival[index] = clock + m.Offset;
            _messages[index] = m;
            _count++;
        }

        /// <summary>SysEx の本体の置き場所を取る。リングの端に収まらなければ先頭へ折り返し、端の余りは詰め物として、この SysEx と一緒に解放する。</summary>
        bool TryStoreSysEx(ReadOnlySpan<byte> data, out int start, out int span)
        {
            start = span = 0;
            if (data.Length == 0) return false;
            var pad = _sysExWrite + data.Length > SysExBytes ? SysExBytes - _sysExWrite : 0;
            if (pad + data.Length > SysExBytes - _sysExUsed) return false;
            start = pad > 0 ? 0 : _sysExWrite;
            span = pad + data.Length;
            _sysExWrite = start + data.Length;
            _sysExUsed += span;
            return true;
        }

        void Track(in MidiMessage m)
        {
            if (!m.IsChannelMessage) return;
            var key = m.Channel * 128 + m.Data1;
            if (m.Command == 0x90 && m.Data2 > 0) _sounding[key]++;
            else if ((m.Command == 0x80 || m.Command == 0x90) && _sounding[key] > 0) _sounding[key]--;
        }

        /// <summary>出したままのノートオンに、ノートオフを出す (溜まっていたノートオフを捨てたので、受け手で鳴りっぱなしにならないように)。</summary>
        public void ReleaseSounding(MidiBuffer output)
        {
            for (int key = 0; key < _sounding.Length; key++)
            {
                if (_sounding[key] == 0) continue;
                _sounding[key] = 0;
                output.Add(new MidiMessage(0, (byte)(0x80 | (key / 128)), (byte)(key % 128), 0));
            }
        }

        /// <summary>溜まっているメッセージを捨てる。</summary>
        public void Clear()
        {
            _head = _count = 0;
            _sysExWrite = _sysExUsed = 0;
        }

        /// <summary>エンジンを動かす前: 溜まっているものも、出したノートの記録も捨てる (止めている間のノートオフは来ないため)。</summary>
        public void Reset()
        {
            Clear();
            Array.Clear(_sounding);
        }
    }
}
