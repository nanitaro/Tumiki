// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using Tumiki.Core.Graph;
using static Tumiki.Audio.Engine.RenderPlan;

namespace Tumiki.Audio.Engine;

/// <summary>接続の解析と、実行時に使うバッファ・遅延線の確保を行う。オーディオスレッドでは呼ばない。</summary>
internal static class RenderPlanBuilder
{
    public static RenderPlan Build(GraphModel graph, IReadOnlyDictionary<Guid, IAudioNode> nodes, EngineFormat format)
    {
        var order = GraphTopology.Sort(graph).Where(n => nodes.ContainsKey(n.Id)).ToList();
        var steps = new Dictionary<Guid, Step>();
        var result = new List<Step>(order.Count);

        foreach (var model in order)
        {
            var node = nodes[model.Id];
            // セッションを通らず作ったプランでも、非対応ノードのバイパスを実行しない。
            if (node is not Tumiki.Audio.Nodes.PendingNode && model.Mode == NodeMode.Bypass && (!model.CanBypass || !node.SupportsBypass)) model.Mode = NodeMode.Mute;
            var ports = node.Ports;
            var audioIn = ports.Where(p => p.Kind == PortKind.Audio && p.Direction == PortDirection.Input).ToList();
            var audioOut = ports.Where(p => p.Kind == PortKind.Audio && p.Direction == PortDirection.Output).ToList();
            var midiIn = ports.Where(p => p.Kind == PortKind.Midi && p.Direction == PortDirection.Input).ToList();
            var midiOut = ports.Where(p => p.Kind == PortKind.Midi && p.Direction == PortDirection.Output).ToList();

            var step = new Step(model, node,
                new ProcessContext(audioIn.Count, audioOut.Count, midiIn.Count, midiOut.Count, format.MaxFrames) { SampleRate = format.SampleRate },
                audioOut, midiOut);

            // 接続元はすでに処理順で前にあるので、その出力バッファを参照できる
            var audioSources = audioIn.Select(p => SourcesFor(graph, steps, model.Id, p.Id, PortKind.Audio).ToArray()).ToArray();
            step.AudioSources = audioSources.Select(list => list.Select(s => s.step.Context.AudioOutputs[s.index]).ToArray()).ToArray();
            step.MidiSources = midiIn.Select(p => SourcesFor(graph, steps, model.Id, p.Id, PortKind.Midi)
                .Select(s => s.step.Context.MidiOutputs[s.index]).ToArray()).ToArray();

            // 遅延補償 (PDC): 入力に届く経路のうち一番遅いものにそろえる
            var arrival = audioSources.SelectMany(list => list).Select(s => s.step.OutLatency).DefaultIfEmpty(0).Max();
            step.AudioDelays = audioSources.Select(list => list.Select(s =>
            {
                var delay = arrival - s.step.OutLatency;
                return delay > 0 ? new DelayLine(delay) : null;
            }).ToArray()).ToArray();
            var latency = Math.Max(0, (node as ILatencyNode)?.LatencySamples ?? 0);
            step.OutLatency = arrival + latency;
            // バイパスしても、後ろの経路から見た遅れは変えない (並列の経路とずれないように)。そのための遅延は先に確保しておく
            step.BypassDelays = [.. Enumerable.Range(0, Math.Min(audioIn.Count, audioOut.Count)).Select(_ => latency > 0 ? new DelayLine(latency) : null)];
            // 切り替えのフェードで、入力をそのまま渡す側の音を作る置き場 (オーディオスレッドで確保しないよう、先に作る)
            step.DryBuffers = [.. step.BypassDelays.Select(_ => new float[format.MaxFrames])];
            // プランを作り直したときは、今のモードから始める (フェードし直さない)
            (step.ProcessedWeight, step.DryWeight) = Weights(model.Mode);

            steps[model.Id] = step;
            result.Add(step);
        }

        return new RenderPlan(result.ToArray(), format)
        {
            MaxLatencySamples = result.Select(s => s.OutLatency).DefaultIfEmpty(0).Max(),
            FadeFrames = Math.Max(1, (int)(format.SampleRate * FadeSeconds)),
        };
    }

    static IEnumerable<(Step step, int index)> SourcesFor(GraphModel graph, Dictionary<Guid, Step> built, Guid nodeId, string portId, PortKind kind)
    {
        foreach (var c in graph.Connections)
        {
            if (c.TargetNodeId != nodeId || c.TargetPortId != portId) continue;
            if (!built.TryGetValue(c.SourceNodeId, out var source)) continue;
            var outputs = kind == PortKind.Audio ? source.AudioOutputPorts : source.MidiOutputPorts;
            var index = outputs.FindIndex(p => p.Id == c.SourcePortId);
            if (index >= 0) yield return (source, index);
        }
    }
}
