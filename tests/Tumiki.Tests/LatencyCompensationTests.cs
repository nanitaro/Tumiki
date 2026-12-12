// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using Tumiki.Audio.Engine;
using Tumiki.Core.Graph;

namespace Tumiki.Tests;

public class LatencyCompensationTests
{
    /// <summary>最初のブロックの先頭だけ 1 を出す。</summary>
    sealed class ImpulseNode : IAudioNode
    {
        bool _done;
        public IReadOnlyList<PortInfo> Ports { get; } = [PortInfo.AudioOut("o", "o")];
        public void Prepare(EngineFormat format) { }
        public void Process(ProcessContext context)
        {
            if (!_done) context.Output(0)[0] = 1f;
            _done = true;
        }
        public void Dispose() { }
    }

    /// <summary>実際に latency サンプル遅らせて、その分を申告するノード (プラグインの代わり)。</summary>
    sealed class DelayingNode(int latency) : ILatencyNode
    {
        readonly DelayLine _delay = new(latency);
        public IReadOnlyList<PortInfo> Ports { get; } = [PortInfo.AudioIn("i", "i"), PortInfo.AudioOut("o", "o")];
        public int LatencySamples => latency;
        public event EventHandler? LatencyChanged { add { } remove { } }
        public void Prepare(EngineFormat format) { }
        public void Process(ProcessContext context) => _delay.Process(context.Input(0), context.Output(0));
        public void Dispose() { }
    }

    sealed class RecordingSink : IAudioNode
    {
        public readonly List<float> Samples = [];
        public IReadOnlyList<PortInfo> Ports { get; } = [PortInfo.AudioIn("i", "i")];
        public void Prepare(EngineFormat format) { }
        public void Process(ProcessContext context) => Samples.AddRange(context.Input(0).ToArray());
        public void Dispose() { }
    }

    static (RenderPlan Plan, RecordingSink Sink) Build(bool compensated)
    {
        Guid impulse = Guid.NewGuid(), delaying = Guid.NewGuid(), sink = Guid.NewGuid();
        var graph = new GraphModel();
        var recording = new RecordingSink();
        var nodes = new Dictionary<Guid, IAudioNode>
        {
            [impulse] = new ImpulseNode(),
            [delaying] = new DelayingNode(compensated ? 10 : 10),
            [sink] = recording,
        };
        foreach (var (id, node) in nodes)
        {
            graph.AddNode(new NodeModel(id, "t", "t"));
            graph.SetPorts(id, node.Ports);
        }
        graph.Connect(new(impulse, "o", delaying, "i"));
        graph.Connect(new(delaying, "o", sink, "i"));  // 遅延のある経路
        graph.Connect(new(impulse, "o", sink, "i"));   // 遅延のない経路
        return (RenderPlan.Build(graph, nodes, new EngineFormat(48000, 64)), recording);
    }

    [Fact]
    public void 並列の経路は遅れの大きい方にそろえられる()
    {
        var (plan, sink) = Build(compensated: true);

        plan.Process(32);

        // 遅延のない経路が 10 サンプル遅らされ、2 つのインパルスが 10 サンプル目で重なる
        Assert.Equal(2f, sink.Samples[10]);
        Assert.Equal(0f, sink.Samples[0]);
        Assert.Equal(2f, sink.Samples.Sum());
        Assert.Equal(10, plan.MaxLatencySamples);
    }

    [Fact]
    public void 遅延が複数のブロックにまたがっても正しく遅れる()
    {
        var (plan, sink) = Build(compensated: true);

        for (int i = 0; i < 4; i++) plan.Process(4); // 4 サンプルずつ: 遅延 10 は 3 ブロックにまたがる

        Assert.Equal(2f, sink.Samples[10]);
        Assert.Equal(2f, sink.Samples.Sum());
    }

    [Fact]
    public void 遅延線は指定のサンプル数だけ遅らせる()
    {
        var line = new DelayLine(3);
        float[] input = [1, 2, 3, 4, 5];
        var output = new float[5];

        line.Process(input, output);

        Assert.Equal([0f, 0f, 0f, 1f, 2f], output);
    }
}
