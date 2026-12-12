// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Collections.Concurrent;
using System.Diagnostics;
using NAudio.Midi;
using Tumiki.Audio.Devices;
using Tumiki.Audio.Engine;
using Tumiki.Audio.Nodes;
using Tumiki.Audio.Session;
using Tumiki.Core.Devices;
using Tumiki.Core.Graph;
using MidiMessage = Tumiki.Audio.Engine.MidiMessage;

namespace Tumiki.Tests;

[Collection("Plugins")]
public sealed class PanicTests
{
    sealed class VirtualClock : IMidiSendClock
    {
        long _now = Stopwatch.Frequency * 10;
        readonly AutoResetEvent _advanced = new(false);
        public long Timestamp => Volatile.Read(ref _now);
        public void Advance(long value) { Volatile.Write(ref _now, value); _advanced.Set(); }
        public void WaitUntil(long timestamp, WaitHandle interrupt)
        {
            if (Timestamp < timestamp) WaitHandle.WaitAny([interrupt, _advanced]);
        }
        public void Dispose() => _advanced.Dispose();
    }

    sealed class Output : IMidiOutput
    {
        public ConcurrentQueue<int> Sent { get; } = new();
        public void Send(int message) => Sent.Enqueue(message);
        public void SendBuffer(byte[] bytes) => Sent.Enqueue(-1);
        public void Dispose() { }
    }

    sealed class QueuedContext : SynchronizationContext
    {
        public ConcurrentQueue<(SendOrPostCallback Callback, object? State)> Pending { get; } = new();
        public override void Post(SendOrPostCallback callback, object? state) => Pending.Enqueue((callback, state));
    }

    [Fact]
    public void MIDI出力のミュートは_UIの待機や予約時刻を待たず_対象デバイスだけ止める()
    {
        var previous = SynchronizationContext.Current;
        var context = new QueuedContext();
        SynchronizationContext.SetSynchronizationContext(context);
        try
        {
            using var session = new GraphSession();
            var model = session.AddNode(MidiOutputNode.TypeId, 0, 0);
            var otherModel = session.AddNode(MidiOutputNode.TypeId, 0, 0);
            var clock = new VirtualClock();
            var otherClock = new VirtualClock();
            var render = new MidiRenderClock(48000, 0);
            render.Start(clock.Timestamp);
            var output = new Output();
            var otherOutput = new Output();
            using var device = new MidiOutputDevice(new(MidiApi.WinMM, "muted", "muted"), output, clock);
            using var other = new MidiOutputDevice(new(MidiApi.WinMM, "other", "other"), otherOutput, otherClock);
            Assert.IsType<MidiOutputNode>(session.GetNode(model.Id)).AttachOutput(device);
            Assert.IsType<MidiOutputNode>(session.GetNode(otherModel.Id)).AttachOutput(other);
            device.Block.Add(new MidiMessage(0, 0x90, 60, 100));
            device.Block.Add(new MidiMessage(48000, 0x90, 62, 100));
            device.Block.AddSysEx(48000, [0xF0, 0x7E, 0xF7]);
            device.Flush(0, render);
            other.Block.Add(new MidiMessage(48000, 0x90, 65, 100));
            other.Flush(0, render);
            device.Start();
            other.Start();
            Assert.True(SpinWait.SpinUntil(() => output.Sent.Count == 1, 5000));

            session.SetNodeMode(model.Id, NodeMode.Mute);
            Assert.True(SpinWait.SpinUntil(() => output.Sent.Count == 49, 5000));
            Assert.Empty(context.Pending);
            Assert.Empty(otherOutput.Sent);
            clock.Advance(render.TimestampAt(96000));
            otherClock.Advance(render.TimestampAt(96000));
            Assert.True(SpinWait.SpinUntil(() => otherOutput.Sent.Count == 1, 5000));
            Assert.Equal(49, output.Sent.Count);
            Assert.Contains(0xB0 | 120 << 8, output.Sent);
            Assert.DoesNotContain(0x90 | 62 << 8 | 100 << 16, output.Sent);

            session.SetNodeMode(model.Id, NodeMode.Normal);
            device.Block.Add(new MidiMessage(0, 0x90, 67, 100));
            device.Flush(96000, render);
            Assert.True(SpinWait.SpinUntil(() => output.Sent.Count == 50, 5000));
        }
        finally { SynchronizationContext.SetSynchronizationContext(previous); }
    }

    sealed class MidiSource : IAudioNode
    {
        public IReadOnlyList<PortInfo> Ports { get; } = [PortInfo.MidiOut("out", "MIDI")];
        public void Prepare(EngineFormat format) { }
        public void Process(ProcessContext context) => context.MidiOutputs[0].Add(new MidiMessage(0, 0x90, 60, 100));
        public void Dispose() { }
    }

    [Fact]
    public void MIDI出力はミュート直後の最初のブロックから転送しない()
    {
        using var device = new MidiOutputDevice(new(MidiApi.WinMM, "fake", "test"), new Output(), new VirtualClock());
        using var source = new MidiSource();
        using var output = new MidiOutputNode([]);
        output.AttachOutput(device);
        var graph = new GraphModel();
        var sourceModel = new NodeModel(Guid.NewGuid(), "test", "source");
        var outputModel = new NodeModel(Guid.NewGuid(), MidiOutputNode.TypeId, "output");
        graph.AddNode(sourceModel);
        graph.SetPorts(sourceModel.Id, source.Ports);
        graph.AddNode(outputModel);
        graph.SetPorts(outputModel.Id, output.Ports);
        graph.Connect(new(sourceModel.Id, "out", outputModel.Id, "in"));
        var plan = RenderPlan.Build(graph, new Dictionary<Guid, IAudioNode>
        {
            [sourceModel.Id] = source, [outputModel.Id] = output,
        }, new EngineFormat(48000, 64));
        plan.Process(64);
        Assert.Equal(1, device.Block.Count);
        device.Block.Clear();
        outputModel.Mode = NodeMode.Mute;
        plan.Process(64);
        Assert.Equal(0, device.Block.Count);
        outputModel.Mode = NodeMode.Normal;
        plan.Process(64);
        Assert.Equal(1, device.Block.Count);
    }

    [Fact]
    public void MIDI出力のパニックは_予約を捨てて_全チャンネルに音を止めるCCを送る()
    {
        var clock = new VirtualClock();
        var render = new MidiRenderClock(48000, 0);
        render.Start(clock.Timestamp);
        var output = new Output();
        using var device = new MidiOutputDevice(new(MidiApi.WinMM, "fake", "test"), output, clock);
        // 1 秒後に鳴るはずのノートオンと SysEx (時計を進めないので、まだ送られない)
        device.Block.Add(new MidiMessage(48000, 0x90, 60, 100));
        device.Block.AddSysEx(48000, [0xF0, 0x7E, 0xF7]);
        device.Flush(0, render);
        device.Start();

        device.RequestPanic();
        Assert.True(SpinWait.SpinUntil(() => output.Sent.Count >= 48, 5000));

        // 時計を進めても、捨てた予約は送られない
        clock.Advance(render.TimestampAt(96000));
        Thread.Sleep(100);
        var sent = output.Sent.ToArray();
        Assert.Equal(48, sent.Length);
        for (int channel = 0; channel < 16; channel++)
        {
            Assert.Equal((0xB0 | channel) | 64 << 8, sent[channel * 3]);
            Assert.Equal((0xB0 | channel) | 120 << 8, sent[channel * 3 + 1]);
            Assert.Equal((0xB0 | channel) | 123 << 8, sent[channel * 3 + 2]);
        }

        // パニックのあとに予約したものは、ふつうに送られる
        device.Block.Add(new MidiMessage(0, 0x91, 62, 100));
        device.Flush(96000, render);
        Assert.True(SpinWait.SpinUntil(() => output.Sent.Count == 49, 5000));
    }

    /// <summary>パニックの回数を数える、テスト専用のノード (音は素通し)。</summary>
    sealed class PanicProbeNode : IPanicAwareNode
    {
        public int Panics;
        public IReadOnlyList<PortInfo> Ports { get; } = [PortInfo.AudioIn("in1", "1"), PortInfo.AudioOut("out1", "1")];
        public void Prepare(EngineFormat format) { }
        public void Process(ProcessContext context) => context.Input(0).CopyTo(context.Output(0));
        public void Panic() => Panics++;
        public void Dispose() { }
    }

    const string ProbeTypeId = "test.panic-probe";

    static GraphSession SessionWithProbe(out NodeModel model, out PanicProbeNode probe)
    {
        NodeRegistry.Register(new NodeTypeInfo(ProbeTypeId, "パニックの確認", "テスト", _ => new PanicProbeNode(), InPalette: false));
        var session = new GraphSession();
        model = session.AddNode(ProbeTypeId, 0, 0);
        probe = (PanicProbeNode)session.GetNode(model.Id)!;
        return session;
    }

    [Fact]
    public void セッションのパニックは_ノードに伝わる_サブグラフの中にも伝わる()
    {
        using var session = SessionWithProbe(out var model, out var probe);
        session.Panic();
        Assert.Equal(1, probe.Panics);

        var group = session.Group([model.Id]);
        var inner = (SubgraphNode)session.GetNode(group.Id)!;
        session.Panic();
        // まとめると中のノードは作り直されるので、サブグラフが例外なく回せたことを確かめる
        Assert.Null(inner.Error);
    }

    [Fact]
    public void バイパスやミュートにするときだけ_そのノードの音を止める()
    {
        using var session = SessionWithProbe(out var model, out var probe);

        session.SetNodeMode(model.Id, NodeMode.Bypass);
        Assert.Equal(1, probe.Panics);
        session.SetNodeMode(model.Id, NodeMode.Mute);   // バイパス → ミュートは、すでに止まっている
        Assert.Equal(1, probe.Panics);
        session.SetNodeMode(model.Id, NodeMode.Normal); // 戻すときは止めない
        Assert.Equal(1, probe.Panics);
        session.SetNodeMode(model.Id, NodeMode.Mute);
        Assert.Equal(2, probe.Panics);
    }
}
