// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Text.Json.Nodes;
using Tumiki.Audio.Engine;
using Tumiki.Audio.Nodes;
using Tumiki.Audio.Session;
using Tumiki.Core.Graph;
using Tumiki.Core.Project;

namespace Tumiki.Tests;

public class NodeModeTests
{
    /// <summary>毎ブロック、先頭に 1 を出し、MIDI を 1 つ出す。</summary>
    sealed class SourceNode : IAudioNode
    {
        public IReadOnlyList<PortInfo> Ports { get; } = [PortInfo.AudioOut("o", "o"), PortInfo.MidiOut("m", "m")];
        public void Prepare(EngineFormat format) { }
        public void Process(ProcessContext context)
        {
            context.Output(0)[0] = 1f;
            context.MidiOutputs[0].Add(new MidiMessage(0, 0x90, 60, 100));
        }
        public void Dispose() { }
    }

    /// <summary>音を半分にし、MIDI は捨てる。遅延を申告できる (プラグインの代わり)。</summary>
    sealed class HalfNode(int latency = 0) : ILatencyNode
    {
        readonly DelayLine? _delay = latency > 0 ? new DelayLine(latency) : null;
        public int Calls;
        public IReadOnlyList<PortInfo> Ports { get; } = [PortInfo.AudioIn("i", "i"), PortInfo.MidiIn("mi", "mi"), PortInfo.AudioOut("o", "o"), PortInfo.MidiOut("mo", "mo")];
        public int LatencySamples => latency;
        public event EventHandler? LatencyChanged { add { } remove { } }
        public void Prepare(EngineFormat format) { }
        public void Process(ProcessContext context)
        {
            Calls++;
            var output = context.Output(0);
            if (_delay != null) _delay.Process(context.Input(0), output);
            else context.Input(0).CopyTo(output);
            for (int i = 0; i < output.Length; i++) output[i] *= 0.5f;
        }
        public void Dispose() { }
    }

    sealed class Sink : IAudioNode
    {
        public readonly List<float> Samples = [];
        public int MidiCount;
        public IReadOnlyList<PortInfo> Ports { get; } = [PortInfo.AudioIn("i", "i"), PortInfo.MidiIn("m", "m")];
        public void Prepare(EngineFormat format) { }
        public void Process(ProcessContext context)
        {
            Samples.AddRange(context.Input(0).ToArray());
            MidiCount += context.MidiInputs[0].Count;
        }
        public void Dispose() { }
    }

    /// <summary>ずっと 1 を出す (フェードの形を見るため)。</summary>
    sealed class ConstantNode : IAudioNode
    {
        public IReadOnlyList<PortInfo> Ports { get; } = [PortInfo.AudioOut("o", "o"), PortInfo.MidiOut("m", "m")];
        public void Prepare(EngineFormat format) { }
        public void Process(ProcessContext context) => context.Output(0).Fill(1f);
        public void Dispose() { }
    }

    /// <summary>
    /// 音源 → 処理 → 受け。parallel なら、音源から受けへの直結の経路も足す (遅延補償を見るため)。
    /// mode はプランを作る前に設定する (保存したファイルを、バイパスのまま開いたときと同じ。フェードしない)。
    /// </summary>
    static (RenderPlan Plan, NodeModel Model, HalfNode Half, Sink Sink) Build(int latency = 0, bool parallel = false, NodeMode mode = NodeMode.Normal, bool constant = false)
    {
        Guid source = Guid.NewGuid(), half = Guid.NewGuid(), sink = Guid.NewGuid();
        var graph = new GraphModel();
        var halfNode = new HalfNode(latency);
        var sinkNode = new Sink();
        var nodes = new Dictionary<Guid, IAudioNode> { [source] = constant ? new ConstantNode() : new SourceNode(), [half] = halfNode, [sink] = sinkNode };
        foreach (var (id, node) in nodes)
        {
            graph.AddNode(new NodeModel(id, "t", "t"));
            graph.SetPorts(id, node.Ports);
        }
        graph.Connect(new(source, "o", half, "i"));
        graph.Connect(new(source, "m", half, "mi"));
        graph.Connect(new(half, "o", sink, "i"));
        graph.Connect(new(half, "mo", sink, "m"));
        if (parallel) graph.Connect(new(source, "o", sink, "i"));
        graph.FindNode(half)!.Mode = mode;
        return (RenderPlan.Build(graph, nodes, new EngineFormat(48000, 64)), graph.FindNode(half)!, halfNode, sinkNode);
    }

    [Fact]
    public void 通常は処理され_バイパスは素通しで_ミュートは無音()
    {
        var (plan, model, half, sink) = Build();
        // 最後のブロックの先頭が、フェードの終わりより後になる数
        var fadeBlocks = plan.FadeFrames / 64 + 2;

        plan.Process(64);
        Assert.Equal(0.5f, sink.Samples[0]);
        Assert.Equal(0, sink.MidiCount);

        // 切り替えのフェード (10 ms) が終わったあとの値を見る
        model.Mode = NodeMode.Bypass;
        for (int i = 0; i < fadeBlocks; i++) plan.Process(64);
        Assert.Equal(1f, sink.Samples[^64]);
        Assert.Equal(fadeBlocks, sink.MidiCount); // MIDI はすぐに素通しになる
        var callsAfterFade = half.Calls;
        plan.Process(64);
        Assert.Equal(callsAfterFade, half.Calls); // フェードが終われば、ノードの処理は呼ばない

        model.Mode = NodeMode.Mute;
        var midiBefore = sink.MidiCount;
        for (int i = 0; i < fadeBlocks; i++) plan.Process(64);
        Assert.Equal(0f, sink.Samples[^64]);
        Assert.Equal(midiBefore, sink.MidiCount);
    }

    [Fact]
    public void 切り替えは_フェードの長さで直線的に変わり_とぶ所がない()
    {
        var (plan, model, half, sink) = Build(constant: true);
        plan.Process(64);
        model.Mode = NodeMode.Bypass;
        for (int i = 0; i < plan.FadeFrames / 64 + 2; i++) plan.Process(64);

        // 処理した音 (0.5) から、そのまま渡す音 (1) へ、FadeFrames かけて移る
        var after = sink.Samples.Skip(64).ToList();
        var maxStep = 0.5f / plan.FadeFrames * 1.01f + 1e-6f;
        for (int i = 1; i < after.Count; i++) Assert.True(Math.Abs(after[i] - after[i - 1]) <= maxStep, $"{i} 番目でとんだ ({after[i - 1]} → {after[i]})");
        Assert.Equal(1f, after[^1]);
        Assert.Equal(0.5f + 0.5f / plan.FadeFrames, after[0], 4);
        // フェードの途中は、ノードを動かし続ける
        Assert.True(half.Calls >= plan.FadeFrames / 64);
    }

    [Fact]
    public void 遅延のあるノードをバイパスしても_並列の経路とずれない()
    {
        var (plan, _, _, sink) = Build(latency: 10, parallel: true, mode: NodeMode.Bypass);

        plan.Process(32);

        // 直結の経路は 10 サンプル遅らされる。バイパスした経路も同じだけ遅れて、10 サンプル目で重なる
        Assert.Equal(2f, sink.Samples[10]);
        Assert.Equal(0f, sink.Samples[0]);
        Assert.Equal(2f, sink.Samples.Sum());
    }

    [Fact]
    public void モードは保存して読み込める_通常のノードはファイルに書かない()
    {
        using var session = new GraphSession();
        var gain = session.AddNode(GainNode.TypeId, 0, 0, new JsonObject { ["gainDb"] = -6.0 });
        var tone = session.AddNode(TestToneNode.TypeId, 0, 0);
        session.SetNodeMode(gain.Id, NodeMode.Bypass);

        var json = session.Save().ToJson();
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(json, "\"mode\""));

        using var loaded = new GraphSession();
        loaded.Load(ProjectDocument.FromJson(json));
        Assert.Equal(NodeMode.Bypass, loaded.Graph.FindNode(gain.Id)!.Mode);
        Assert.Equal(NodeMode.Normal, loaded.Graph.FindNode(tone.Id)!.Mode);
    }

    [Fact]
    public void まとめて_ほどいても_モードは残る()
    {
        using var session = new GraphSession();
        var gain = session.AddNode(GainNode.TypeId, 0, 0);
        session.SetNodeMode(gain.Id, NodeMode.Mute);

        var group = session.Group([gain.Id]);
        session.Ungroup(group.Id);

        Assert.Equal(NodeMode.Mute, session.Graph.FindNode(gain.Id)!.Mode);
    }

    [Fact]
    public void モードの切り替えを元に戻せる_削除を戻してもモードは残る()
    {
        using var session = new GraphSession();
        var gain = session.AddNode(GainNode.TypeId, 0, 0);
        session.History.Execute(new NodeModeCommand("バイパス", [(gain.Id, NodeMode.Normal, NodeMode.Bypass)]), session);
        Assert.Equal(NodeMode.Bypass, gain.Mode);

        session.History.Execute(new RemoveNodesCommand([gain.Id]), session);
        session.History.Undo(session);
        Assert.Equal(NodeMode.Bypass, session.Graph.FindNode(gain.Id)!.Mode);

        session.History.Undo(session);
        Assert.Equal(NodeMode.Normal, session.Graph.FindNode(gain.Id)!.Mode);
    }
}
