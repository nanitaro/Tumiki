// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Text.Json.Nodes;
using Tumiki.Audio.Engine;
using Tumiki.Core.Graph;

namespace Tumiki.Audio.Nodes;

/// <summary>ベロシティ。ノートオンの強さに、曲線 (べき乗)・固定・範囲の制限をかける。</summary>
public sealed class MidiVelocityNode : IAudioNode
{
    public const string TypeId = "util.midi.velocity";

    byte[] _table = BuildTable(1.0, 0, 1, 127);
    int _channel;

    public MidiVelocityNode(JsonObject settings) => Apply(settings);

    public IReadOnlyList<PortInfo> Ports { get; } = [PortInfo.MidiIn("in", "MIDI"), PortInfo.MidiOut("out", "MIDI")];

    /// <summary>
    /// 入力 1〜127 → 出力の表を作る。(入力 / 127)^curve を 127 倍する: curve が 1 より大きいと、弱く弾いたときの音が小さくなり (ソフト)、
    /// 1 より小さいと、強くなる (ハード)。fixedVelocity が 0 でなければ、いつもその強さにする。最後に、最小〜最大の範囲に収める。
    /// </summary>
    public static byte[] BuildTable(double curve, int fixedVelocity, int min, int max)
    {
        var table = new byte[128];
        min = Math.Clamp(min, 1, 127);
        max = Math.Clamp(max, min, 127);
        for (int v = 1; v < 128; v++)
        {
            var shaped = fixedVelocity > 0 ? fixedVelocity : (int)Math.Round(127 * Math.Pow(v / 127.0, curve));
            table[v] = (byte)Math.Clamp(shaped, min, max);
        }
        return table;
    }

    void Apply(JsonObject settings)
    {
        var table = BuildTable(
            Math.Clamp(NodeSettings.GetDouble(settings, "curve", 1.0), 0.25, 4.0),
            Math.Clamp(NodeSettings.GetInt(settings, "fixedVelocity", 0), 0, 127),
            NodeSettings.GetInt(settings, "min", 1),
            NodeSettings.GetInt(settings, "max", 127));
        // 表は丸ごと差し替える (オーディオスレッドが、作りかけの表を読まないように)
        Volatile.Write(ref _table, table);
        Volatile.Write(ref _channel, Math.Clamp(NodeSettings.GetInt(settings, "channel", 0), 0, 16));
    }

    public bool TryApplySettings(JsonObject settings)
    {
        Apply(settings);
        return true;
    }

    public void Prepare(EngineFormat format) { }

    public void Process(ProcessContext context)
    {
        var table = Volatile.Read(ref _table);
        var channel = Volatile.Read(ref _channel);
        var input = context.MidiInputs[0];
        var output = context.MidiOutputs[0];
        foreach (ref readonly var m in input.Messages)
        {
            if (MidiNote.IsOn(m) && MidiNote.Matches(m, channel)) output.Add(m with { Data2 = table[m.Data2] });
            else output.AddFrom(input, m);
        }
    }

    public void Dispose() { }
}
