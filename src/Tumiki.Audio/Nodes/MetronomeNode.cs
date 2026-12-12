// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Text.Json.Nodes;
using Tumiki.Audio.Engine;
using Tumiki.Core.Graph;

namespace Tumiki.Audio.Nodes;

/// <summary>
/// メトロノーム。トランスポートのテンポと拍子に合わせて、拍の頭でクリックを鳴らし、MIDI のノートも出す (ドラム音源を鳴らすため)。
/// 拍の位置は、ブロックの先頭の位置とテンポからサンプル単位で求める (ブロックの境目に拍が来ても、落としたり 2 回鳴らしたりしない)。
/// </summary>
public sealed class MetronomeNode : IAudioNode
{
    public const string TypeId = "util.metronome";

    /// <summary>クリックの長さ (秒)。</summary>
    const double ClickSeconds = 0.03;

    /// <summary>MIDI のノート (GM のドラム: 76 = ハイ・ウッドブロック、77 = ロー・ウッドブロック)。チャンネル 10。</summary>
    public const byte AccentNote = 76, BeatNote = 77;
    const byte DrumStatus = 0x99;

    float _level;
    int _accent;
    int _whenStopped;
    int _sampleRate = 48000;

    // オーディオスレッドだけが使う状態
    long _lastBeat = -1;
    double _lastEndPpq = double.NegativeInfinity;
    double _freePpq;
    int _clickPosition = -1;
    double _clickFrequency;
    float _clickGain;
    int _noteOffIn = -1;
    byte _noteOffNote;
    readonly int[] _beatOffsets = new int[16];
    readonly bool[] _beatAccents = new bool[16];

    public MetronomeNode(JsonObject settings)
    {
        Apply(settings);
        Ports = [PortInfo.AudioOut("out1", "L"), PortInfo.AudioOut("out2", "R"), PortInfo.MidiOut("midi", "MIDI")];
    }

    public IReadOnlyList<PortInfo> Ports { get; }

    void Apply(JsonObject settings)
    {
        Volatile.Write(ref _level, GainNode.DbToGain(NodeSettings.GetDouble(settings, "levelDb", -12)));
        Volatile.Write(ref _accent, settings["accent"]?.GetValue<bool>() ?? true ? 1 : 0);
        Volatile.Write(ref _whenStopped, settings["whenStopped"]?.GetValue<bool>() ?? false ? 1 : 0);
    }

    public bool TryApplySettings(JsonObject settings)
    {
        Apply(settings);
        return true;
    }

    public void Prepare(EngineFormat format) => _sampleRate = format.SampleRate;

    public void Process(ProcessContext context)
    {
        var frames = context.Frames;
        var transport = context.Transport;
        var midi = context.MidiOutputs[0];

        // 前のブロックの続きのノートオフ
        if (_noteOffIn >= 0)
        {
            if (_noteOffIn < frames)
            {
                midi.Add(new MidiMessage(_noteOffIn, (byte)(DrumStatus - 0x10), _noteOffNote, 0));
                _noteOffIn = -1;
            }
            else
            {
                _noteOffIn -= frames;
            }
        }

        var beats = FindBeats(transport, frames);

        var left = context.Output(0);
        var level = Volatile.Read(ref _level);
        var accentOn = Volatile.Read(ref _accent) != 0;
        var length = (int)(ClickSeconds * _sampleRate);
        var next = 0;
        for (int f = 0; f < frames; f++)
        {
            if (next < beats && _beatOffsets[next] == f)
            {
                var accent = _beatAccents[next] && accentOn;
                StartClick(accent, level);
                var note = accent ? AccentNote : BeatNote;
                // 前の音のノートオフがまだなら、先に送る
                if (_noteOffIn >= 0) midi.Add(new MidiMessage(f, (byte)(DrumStatus - 0x10), _noteOffNote, 0));
                midi.Add(new MidiMessage(f, DrumStatus, note, accent ? (byte)127 : (byte)100));
                _noteOffNote = note;
                _noteOffIn = f + length;
                if (_noteOffIn < frames)
                {
                    midi.Add(new MidiMessage(_noteOffIn, (byte)(DrumStatus - 0x10), note, 0));
                    _noteOffIn = -1;
                }
                else
                {
                    _noteOffIn -= frames;
                }
                next++;
            }
            if (_clickPosition >= 0)
            {
                var t = _clickPosition / (double)_sampleRate;
                left[f] = (float)(Math.Sin(2 * Math.PI * _clickFrequency * t) * Math.Exp(-t / (ClickSeconds / 5))) * _clickGain;
                if (++_clickPosition >= length) _clickPosition = -1;
            }
        }
        left.CopyTo(context.Output(1));
    }

    void StartClick(bool accent, float level)
    {
        _clickPosition = 0;
        _clickFrequency = accent ? 1500 : 1000;
        // 強調しない拍は少し小さくする
        _clickGain = accent ? level : level * 0.7f;
    }

    /// <summary>このブロックに入る拍の位置を _beatOffsets に書き、その数を返す。</summary>
    int FindBeats(in TransportState transport, int frames)
    {
        var ppqPerSample = transport.Tempo / 60.0 / _sampleRate;
        double startPpq;
        if (transport.IsPlaying)
        {
            startPpq = transport.PositionPpq;
        }
        else if (Volatile.Read(ref _whenStopped) != 0)
        {
            // 止まっていても鳴らすときは、自分の位置をテンポどおりに進める
            startPpq = _freePpq;
            _freePpq += frames * ppqPerSample;
        }
        else
        {
            _lastBeat = -1;
            _lastEndPpq = double.NegativeInfinity;
            return 0;
        }

        // 位置が戻ったら (巻き戻し、別の位置へ移ったとき)、前に鳴らした拍の記録を消す
        if (startPpq < _lastEndPpq - 1e-6) _lastBeat = -1;
        var endPpq = startPpq + frames * ppqPerSample;
        _lastEndPpq = endPpq;

        var beatPpq = 4.0 / transport.TimeSigDenominator;
        var count = 0;
        // ブロックの先頭ちょうどの拍も入れる (誤差で少し前にずれていても、前のブロックで鳴らしていなければここで鳴らす)
        for (var beat = (long)Math.Ceiling(startPpq / beatPpq - 1e-6); count < _beatOffsets.Length; beat++)
        {
            var offset = (long)Math.Round((beat * beatPpq - startPpq) / ppqPerSample);
            if (offset >= frames) break;
            if (beat <= _lastBeat) continue;
            _beatOffsets[count] = (int)Math.Clamp(offset, 0, frames - 1);
            _beatAccents[count] = beat % transport.TimeSigNumerator == 0;
            _lastBeat = beat;
            count++;
        }
        return count;
    }

    public void Dispose() { }
}
