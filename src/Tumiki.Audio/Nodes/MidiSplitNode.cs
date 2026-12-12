// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Text.Json.Nodes;
using Tumiki.Audio.Engine;
using Tumiki.Core.Graph;
using Tumiki.Audio.Resources;

namespace Tumiki.Audio.Nodes;

/// <summary>鍵盤の振り分け。分かれ目の音より低いノートは「低」の出力へ、高い (分かれ目の音を含む) ノートは「高」の出力へ送る。</summary>
public sealed class MidiSplitNode : IAudioNode
{
    public const string TypeId = "util.midi.split";

    const byte Low = 1;
    const byte High = 2;

    int _splitNote;

    /// <summary>(チャンネル, 音) ごとの、ノートオンを送った出力 (Low / High)。ノートオフを同じ出力へ送る。</summary>
    readonly byte[] _route = new byte[16 * 128];

    public MidiSplitNode(JsonObject settings) => Apply(settings);

    public IReadOnlyList<PortInfo> Ports { get; } =
        [PortInfo.MidiIn("in", "MIDI"), PortInfo.MidiOut("low", Strings.Split_Low), PortInfo.MidiOut("high", Strings.Split_High)];

    void Apply(JsonObject settings) => Volatile.Write(ref _splitNote, Math.Clamp(NodeSettings.GetInt(settings, "splitNote", 60), 0, 127));

    public bool TryApplySettings(JsonObject settings)
    {
        Apply(settings);
        return true;
    }

    public void Prepare(EngineFormat format) => Array.Clear(_route);

    public void Process(ProcessContext context)
    {
        var split = Volatile.Read(ref _splitNote);
        var input = context.MidiInputs[0];
        var low = context.MidiOutputs[0];
        var high = context.MidiOutputs[1];
        foreach (ref readonly var m in input.Messages)
        {
            var isNote = m.IsChannelMessage && (MidiNote.IsOn(m) || MidiNote.IsOff(m) || MidiNote.IsPolyPressure(m));
            if (!isNote)
            {
                // コントロールチェンジ、ピッチベンド、プログラムチェンジ、SysEx などは、どちらの音源にも必要なので、両方へ送る
                low.AddFrom(input, m);
                high.AddFrom(input, m);
                continue;
            }

            var key = MidiNote.Key(m);
            byte route;
            if (MidiNote.IsOn(m))
            {
                route = m.Data1 < split ? Low : High;
                _route[key] = route;
            }
            else
            {
                // ノートオフとポリフォニック・プレッシャーは、ノートオンを送った出力へ。見ていなければ、今の分かれ目で決める
                route = _route[key];
                if (route == 0) route = m.Data1 < split ? Low : High;
                if (MidiNote.IsOff(m)) _route[key] = 0;
            }
            (route == Low ? low : high).Add(m);
        }
    }

    public void Dispose() { }
}
