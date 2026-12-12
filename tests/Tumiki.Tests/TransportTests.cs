// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using Tumiki.Audio.Engine;
using Tumiki.Audio.Nodes;
using Tumiki.Audio.Session;
using Tumiki.Core.Graph;
using Tumiki.Core.Project;

namespace Tumiki.Tests;

public class TransportTests
{
    /// <summary>受け取った時間情報を記録するだけのノード。</summary>
    sealed class Recorder : IAudioNode
    {
        public List<TransportState> States { get; } = [];

        public IReadOnlyList<PortInfo> Ports { get; } = [PortInfo.AudioOut("out1", "1")];

        public void Prepare(EngineFormat format) { }

        public void Process(ProcessContext context) => States.Add(context.Transport);

        public void Dispose() { }
    }

    static RenderPlan PlanWith(Recorder recorder)
    {
        var graph = new GraphModel();
        var model = new NodeModel(Guid.NewGuid(), "test", "recorder", null);
        graph.AddNode(model);
        graph.SetPorts(model.Id, recorder.Ports);
        return RenderPlan.Build(graph, new Dictionary<Guid, IAudioNode> { [model.Id] = recorder }, new EngineFormat(48000, 480));
    }

    [Fact]
    public void 止まっている間は位置が進まず_再生すると進む()
    {
        var recorder = new Recorder();
        var engine = new AudioEngine();
        engine.SetPlan(PlanWith(recorder));
        engine.Transport.Tempo = 120;

        engine.ProcessBlock(480, 48000);
        Assert.False(recorder.States[0].IsPlaying);
        engine.ProcessBlock(480, 48000);
        Assert.Equal(0, recorder.States[1].PositionSamples);

        engine.Transport.IsPlaying = true;
        for (int i = 0; i < 100; i++) engine.ProcessBlock(480, 48000); // 100 ブロック = 1 秒
        engine.ProcessBlock(480, 48000);
        var last = recorder.States[^1];
        Assert.True(last.IsPlaying);
        Assert.Equal(48000, last.PositionSamples);
        Assert.Equal(2.0, last.PositionPpq, 6); // 120 BPM で 1 秒 = 2 拍
    }

    [Fact]
    public void 巻き戻すと次のブロックの先頭が0に戻る()
    {
        var recorder = new Recorder();
        var engine = new AudioEngine();
        engine.SetPlan(PlanWith(recorder));
        engine.Transport.IsPlaying = true;
        for (int i = 0; i < 10; i++) engine.ProcessBlock(480, 48000);

        engine.Transport.Rewind();
        engine.ProcessBlock(480, 48000);
        Assert.Equal(0, recorder.States[^1].PositionSamples);
        Assert.Equal(0, recorder.States[^1].PositionPpq);
    }

    [Fact]
    public void ブロックの途中の位置と_小節の先頭が計算できる()
    {
        var state = new TransportState(120, 3, 4, true, 0, 5.0); // 3/4 拍子: 1 小節 = 3 拍
        Assert.Equal(3.0, state.BarLengthPpq);
        Assert.Equal(3.0, state.BarStartPpq);
        var later = state.Advanced(48000, 48000); // 1 秒後
        Assert.Equal(48000, later.PositionSamples);
        Assert.Equal(7.0, later.PositionPpq, 6);
        Assert.Equal(6.0, later.BarStartPpq);
        // 停止中は、サンプル数だけが進み、4 分音符の位置は動かない
        Assert.Equal(5.0, (state with { IsPlaying = false }).Advanced(48000, 48000).PositionPpq);
    }

    [Fact]
    public void テンポと拍子の範囲は丸められ_プロジェクトに保存して戻る()
    {
        using var session = new GraphSession();
        session.Engine.Transport.Tempo = 1000;
        Assert.Equal(400, session.Engine.Transport.Tempo);
        session.Engine.Transport.Tempo = 93.5;
        session.Engine.Transport.TimeSigNumerator = 7;
        session.Engine.Transport.TimeSigDenominator = 9; // 近い値 (16) になる
        Assert.Equal(16, session.Engine.Transport.TimeSigDenominator);

        var json = session.Save().ToJson();
        using var loaded = new GraphSession();
        loaded.Load(ProjectDocument.FromJson(json));
        Assert.Equal(93.5, loaded.Engine.Transport.Tempo);
        Assert.Equal(7, loaded.Engine.Transport.TimeSigNumerator);
        Assert.Equal(16, loaded.Engine.Transport.TimeSigDenominator);
    }
}
