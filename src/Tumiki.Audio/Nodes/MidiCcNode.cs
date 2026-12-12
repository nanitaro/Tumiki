// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Text.Json.Nodes;
using Tumiki.Audio.Engine;
using Tumiki.Core.Graph;

namespace Tumiki.Audio.Nodes;

/// <summary>
/// CC の変換と絞り込み。決めた 1 つの CC を、別の CC に変える (値の範囲も変えられる。最小 &gt; 最大で反転)、または捨てる。
/// 「ほかの CC も通す」を切ると、そのほかのコントロールチェンジを捨てる (ノートやピッチベンドなどは、いつも通す)。
/// </summary>
public sealed class MidiCcNode : IAudioNode
{
    public const string TypeId = "util.midi.cc";

    int _source;
    int _target;
    int _outMin;
    int _outMax;
    int _drop;
    int _passOthers;
    int _channel;

    public MidiCcNode(JsonObject settings) => Apply(settings);

    public IReadOnlyList<PortInfo> Ports { get; } = [PortInfo.MidiIn("in", "MIDI"), PortInfo.MidiOut("out", "MIDI")];

    void Apply(JsonObject settings)
    {
        Volatile.Write(ref _source, Math.Clamp(NodeSettings.GetInt(settings, "source", 1), 0, 127));
        Volatile.Write(ref _target, Math.Clamp(NodeSettings.GetInt(settings, "target", 1), 0, 127));
        Volatile.Write(ref _outMin, Math.Clamp(NodeSettings.GetInt(settings, "outMin", 0), 0, 127));
        Volatile.Write(ref _outMax, Math.Clamp(NodeSettings.GetInt(settings, "outMax", 127), 0, 127));
        Volatile.Write(ref _drop, NodeSettings.GetBool(settings, "drop", false) ? 1 : 0);
        Volatile.Write(ref _passOthers, NodeSettings.GetBool(settings, "passOthers", true) ? 1 : 0);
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
        var source = Volatile.Read(ref _source);
        var target = Volatile.Read(ref _target);
        var outMin = Volatile.Read(ref _outMin);
        var outMax = Volatile.Read(ref _outMax);
        var drop = Volatile.Read(ref _drop) != 0;
        var passOthers = Volatile.Read(ref _passOthers) != 0;
        var channel = Volatile.Read(ref _channel);
        var input = context.MidiInputs[0];
        var output = context.MidiOutputs[0];
        foreach (ref readonly var m in input.Messages)
        {
            if (m.Command != 0xB0 || !MidiNote.Matches(m, channel))
            {
                output.AddFrom(input, m);
                continue;
            }
            if (m.Data1 == source)
            {
                if (drop) continue;
                var value = (int)Math.Round(outMin + m.Data2 / 127.0 * (outMax - outMin));
                output.Add(m with { Data1 = (byte)target, Data2 = (byte)Math.Clamp(value, 0, 127) });
            }
            else if (passOthers)
            {
                output.Add(m);
            }
        }
    }

    public void Dispose() { }
}
