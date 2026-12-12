// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using Tumiki.Audio.Engine;
using Tumiki.Core.Graph;

namespace Tumiki.Tests;

public class RenderPlanTests
{
    sealed class RealtimeSourceNode : IAudioNode
    {
        public IReadOnlyList<PortInfo> Ports { get; } = [PortInfo.AudioOut("a", "a"), PortInfo.MidiOut("m", "m")];
        public void Prepare(EngineFormat format) { }
        public void Process(ProcessContext context)
        {
            context.Output(0).Fill(0.25f);
            context.MidiOutputs[0].Add(new MidiMessage(0, 0x90, 60, 100));
        }
        public void Dispose() { }
    }

    sealed class RealtimeDelayNode : ILatencyNode
    {
        readonly DelayLine _delay = new(8);
        public IReadOnlyList<PortInfo> Ports { get; } = [PortInfo.AudioIn("i", "i"), PortInfo.AudioOut("o", "o"), PortInfo.MidiIn("m", "m"), PortInfo.MidiOut("n", "n")];
        public int LatencySamples => 8;
        public event EventHandler? LatencyChanged { add { } remove { } }
        public void Prepare(EngineFormat format) { }
        public void Process(ProcessContext context)
        {
            _delay.Process(context.Input(0), context.Output(0));
            context.MidiOutputs[0].AddRange(context.MidiInputs[0]);
        }
        public void Dispose() { }
    }

    [Fact]
    public void 構築後の音声とMIDIの合流と遅延補償とフェードはメモリを確保しない()
    {
        Guid a = Guid.NewGuid(), b = Guid.NewGuid(), d = Guid.NewGuid(), output = Guid.NewGuid();
        var (graph, nodes) = Build((a, new RealtimeSourceNode()), (b, new RealtimeSourceNode()),
            (d, new RealtimeDelayNode()), (output, new RealtimeDelayNode()));
        graph.Connect(new(a, "a", d, "i"));
        graph.Connect(new(a, "m", d, "m"));
        graph.Connect(new(d, "o", output, "i"));
        graph.Connect(new(d, "n", output, "m"));
        graph.Connect(new(b, "a", output, "i"));
        graph.Connect(new(b, "m", output, "m"));
        var model = graph.Nodes.Single(n => n.Id == output);
        var plan = RenderPlan.Build(graph, nodes, new EngineFormat(48000, 64));
        for (int i = 0; i < 128; i++)
        {
            model.Mode = (NodeMode)(i % 3);
            plan.Process(64);
        }

        var before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 128; i++)
        {
            model.Mode = (NodeMode)(i % 3);
            plan.Process(64);
        }
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(0, allocated);
        Assert.Equal(16, plan.MaxLatencySamples);
        Assert.Null(plan.FailedNodeId);
    }

    /// <summary>一定値を出すノード。</summary>
    sealed class ConstantNode(float value) : IAudioNode
    {
        public IReadOnlyList<PortInfo> Ports { get; } = [PortInfo.AudioOut("o", "o")];
        public void Prepare(EngineFormat format) { }
        public void Process(ProcessContext context) => context.Output(0).Fill(value);
        public void Dispose() { }
    }

    /// <summary>入力を記録するノード。</summary>
    sealed class SinkNode : IAudioNode
    {
        public IReadOnlyList<PortInfo> Ports { get; } = [PortInfo.AudioIn("i", "i"), PortInfo.MidiIn("m", "m")];
        public float[] LastAudio = [];
        public List<MidiMessage> LastMidi = [];
        public void Prepare(EngineFormat format) { }
        public void Process(ProcessContext context)
        {
            LastAudio = context.Input(0).ToArray();
            LastMidi = context.MidiInputs[0].Messages.ToArray().ToList();
        }
        public void Dispose() { }
    }

    /// <summary>決まった MIDI メッセージを出すノード。</summary>
    sealed class MidiSourceNode(params MidiMessage[] messages) : IAudioNode
    {
        public IReadOnlyList<PortInfo> Ports { get; } = [PortInfo.MidiOut("m", "m")];
        public void Prepare(EngineFormat format) { }
        public void Process(ProcessContext context)
        {
            foreach (var m in messages) context.MidiOutputs[0].Add(m);
        }
        public void Dispose() { }
    }

    sealed class ThrowingNode : IAudioNode
    {
        public IReadOnlyList<PortInfo> Ports { get; } = [PortInfo.AudioOut("o", "o")];
        public int Calls;
        public void Prepare(EngineFormat format) { }
        public void Process(ProcessContext context)
        {
            Calls++;
            context.Output(0).Fill(1);
            throw new InvalidOperationException("壊れたノード");
        }
        public void Dispose() { }
    }

    static (GraphModel, Dictionary<Guid, IAudioNode>) Build(params (Guid Id, IAudioNode Node)[] nodes)
    {
        var graph = new GraphModel();
        var dict = new Dictionary<Guid, IAudioNode>();
        foreach (var (id, node) in nodes)
        {
            graph.AddNode(new NodeModel(id, "test", "test"));
            graph.SetPorts(id, node.Ports);
            dict[id] = node;
        }
        return (graph, dict);
    }

    [Fact]
    public void 複数の接続元は足し合わされる()
    {
        Guid a = Guid.NewGuid(), b = Guid.NewGuid(), s = Guid.NewGuid();
        var sink = new SinkNode();
        var (graph, nodes) = Build((a, new ConstantNode(0.25f)), (b, new ConstantNode(0.5f)), (s, sink));
        graph.Connect(new(a, "o", s, "i"));
        graph.Connect(new(b, "o", s, "i"));

        var plan = RenderPlan.Build(graph, nodes, new EngineFormat(48000, 64));
        plan.Process(32);

        Assert.Equal(32, sink.LastAudio.Length);
        Assert.All(sink.LastAudio, v => Assert.Equal(0.75f, v));
    }

    [Fact]
    public void つながっていない入力は無音()
    {
        Guid s = Guid.NewGuid();
        var sink = new SinkNode();
        var (graph, nodes) = Build((s, sink));

        RenderPlan.Build(graph, nodes, new EngineFormat(48000, 64)).Process(64);

        Assert.All(sink.LastAudio, v => Assert.Equal(0f, v));
    }

    [Fact]
    public void 複数のMIDIはオフセット順にまとめられる()
    {
        Guid a = Guid.NewGuid(), b = Guid.NewGuid(), s = Guid.NewGuid();
        var sink = new SinkNode();
        var (graph, nodes) = Build(
            (a, new MidiSourceNode(new MidiMessage(10, 0x90, 60, 100), new MidiMessage(30, 0x80, 60, 0))),
            (b, new MidiSourceNode(new MidiMessage(20, 0xC0, 5, 0))),
            (s, sink));
        graph.Connect(new(a, "m", s, "m"));
        graph.Connect(new(b, "m", s, "m"));

        RenderPlan.Build(graph, nodes, new EngineFormat(48000, 64)).Process(64);

        Assert.Equal([10, 20, 30], sink.LastMidi.Select(m => m.Offset));
    }

    [Fact]
    public void 例外を出したノードは止めて無音にする()
    {
        Guid t = Guid.NewGuid(), s = Guid.NewGuid();
        var bad = new ThrowingNode();
        var sink = new SinkNode();
        var (graph, nodes) = Build((t, bad), (s, sink));
        graph.Connect(new(t, "o", s, "i"));
        var plan = RenderPlan.Build(graph, nodes, new EngineFormat(48000, 64));

        plan.Process(64);
        plan.Process(64);

        Assert.Equal(1, bad.Calls);
        Assert.Equal(t, plan.FailedNodeId);
        Assert.All(sink.LastAudio, v => Assert.Equal(0f, v));
    }
}
