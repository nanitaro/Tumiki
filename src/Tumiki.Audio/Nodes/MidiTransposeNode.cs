// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Text.Json.Nodes;
using Tumiki.Audio.Engine;
using Tumiki.Core.Graph;

namespace Tumiki.Audio.Nodes;

/// <summary>トランスポーズ。ノート (ノートオン・オフ、ポリフォニック・プレッシャー) の高さを、半音単位でずらす。</summary>
public sealed class MidiTransposeNode : IAudioNode
{
    public const string TypeId = "util.midi.transpose";

    const short NoEntry = -1;
    const short Dropped = -2;

    int _semitones;
    int _channel;
    int _skipDrums;
    int _drumChannel;

    // null は未指定。GS / XG は区別せず、後から届いた明示指定を使う。
    readonly bool?[] _percussion = new bool?[16];
    readonly byte[] _bankMsb = new byte[16];

    /// <summary>(チャンネル, 元の音) ごとの、ノートオンで出した音。NoEntry は通していない、Dropped は範囲外で捨てた。</summary>
    readonly short[] _sounding = new short[16 * 128];

    public MidiTransposeNode(JsonObject settings)
    {
        Array.Fill(_sounding, NoEntry);
        Apply(settings);
    }

    public IReadOnlyList<PortInfo> Ports { get; } = [PortInfo.MidiIn("in", "MIDI"), PortInfo.MidiOut("out", "MIDI")];

    void Apply(JsonObject settings)
    {
        Volatile.Write(ref _semitones, Math.Clamp(NodeSettings.GetInt(settings, "semitones", 0), -48, 48));
        Volatile.Write(ref _channel, Math.Clamp(NodeSettings.GetInt(settings, "channel", 0), 0, 16));
        Volatile.Write(ref _skipDrums, NodeSettings.GetBool(settings, "skipDrums", true) ? 1 : 0);
        Volatile.Write(ref _drumChannel, Math.Clamp(NodeSettings.GetInt(settings, "drumChannel", 10), 1, 16) - 1);
    }

    public bool TryApplySettings(JsonObject settings)
    {
        Apply(settings);
        return true;
    }

    /// <summary>エンジンを動かす前に呼ばれる。止めたあとのノートオフは来ないので、覚えていた音は捨てる。</summary>
    public void Prepare(EngineFormat format)
    {
        Array.Fill(_sounding, NoEntry);
        ResetPartModes();
    }

    void ResetPartModes()
    {
        Array.Clear(_percussion);
        Array.Clear(_bankMsb);
    }

    public void Process(ProcessContext context)
    {
        var semitones = Volatile.Read(ref _semitones);
        var channel = Volatile.Read(ref _channel);
        var skipDrums = Volatile.Read(ref _skipDrums) != 0;
        var drumChannel = Volatile.Read(ref _drumChannel);
        var input = context.MidiInputs[0];
        var output = context.MidiOutputs[0];
        input.SortByOffset();
        foreach (ref readonly var m in input.Messages)
        {
            if (m.IsSysEx)
            {
                var data = input.GetSysEx(m);
                if (MidiPartMode.IsResetSysEx(data))
                {
                    ResetPartModes();
                    Array.Fill(_sounding, NoEntry);
                }
                else if (MidiPartMode.TryReadPartModeSysEx(data, out int part, out bool percussion))
                    _percussion[part] = percussion;
                output.AddFrom(input, m);
                continue;
            }
            // 除外機能が無効な間も受信状態を追跡する。
            if (m.Command == 0xB0 && m.Data1 == 0 && m.Data2 <= 127)
                _bankMsb[m.Channel] = m.Data2;

            if (m.Data1 > 127 || !(MidiNote.IsOn(m) || MidiNote.IsOff(m) || MidiNote.IsPolyPressure(m)))
            {
                output.AddFrom(input, m);
                continue;
            }

            var key = MidiNote.Key(m);
            var isDrum = _percussion[m.Channel] ??
                (m.Channel == drumChannel || _bankMsb[m.Channel] is 120 or 127);
            var applies = MidiNote.Matches(m, channel) && !(skipDrums && isDrum);
            if (MidiNote.IsOn(m))
            {
                // 移調しないノートも記録し、判定や設定が変わった後も対応を維持する。
                var note = m.Data1 + (applies ? semitones : 0);
                if (note is < 0 or > 127)
                {
                    _sounding[key] = Dropped;
                    continue;
                }
                _sounding[key] = (short)note;
                output.Add(m with { Data1 = (byte)note });
            }
            else if (MidiNote.IsOff(m))
            {
                var note = _sounding[key];
                _sounding[key] = NoEntry;
                if (note == Dropped) continue;
                // ノートオンを見ていない (このノードを置く前に押された音) ときは、ずらさずに通す
                output.Add(note == NoEntry ? m : m with { Data1 = (byte)note });
            }
            else
            {
                // ポリフォニック・プレッシャーは、押している音に合わせる。押していなければ、今の設定でずらす
                var note = _sounding[key];
                if (note == Dropped) continue;
                var shifted = note >= 0 ? note : m.Data1 + (applies ? semitones : 0);
                if (shifted is < 0 or > 127) continue;
                output.Add(m with { Data1 = (byte)shifted });
            }
        }
    }

    public void Dispose() { }
}
