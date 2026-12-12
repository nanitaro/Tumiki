// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Text.Json.Nodes;
using Tumiki.Audio.Engine;
using Tumiki.Audio.Nodes;
using Tumiki.Audio.Session;
using Tumiki.Core.Graph;
using Tumiki.Core.Project;

namespace Tumiki.Tests;

public class SubgraphTests
{
    static readonly EngineFormat Format = new(48000, 480);

    /// <summary>テスト信号 → ゲイン (-6 dB) → ゲイン (-6 dB) → レベルメーター。</summary>
    static (GraphSession Session, Guid Tone, Guid Gain1, Guid Gain2, Guid Meter) Chain()
    {
        var session = new GraphSession();
        var tone = session.AddNode(TestToneNode.TypeId, 0, 0, new JsonObject { ["frequency"] = 440, ["levelDb"] = 0.0 });
        var gain1 = session.AddNode(GainNode.TypeId, 200, 0, new JsonObject { ["gainDb"] = -6.0206 });
        var gain2 = session.AddNode(GainNode.TypeId, 400, 0, new JsonObject { ["gainDb"] = -6.0206 });
        var meter = session.AddNode(LevelMeterNode.TypeId, 600, 0);
        Assert.Equal(ConnectionCheck.Ok, session.Connect(new(tone.Id, "out1", gain1.Id, "in1")));
        Assert.Equal(ConnectionCheck.Ok, session.Connect(new(gain1.Id, "out1", gain2.Id, "in1")));
        Assert.Equal(ConnectionCheck.Ok, session.Connect(new(gain2.Id, "out1", meter.Id, "in1")));
        return (session, tone.Id, gain1.Id, gain2.Id, meter.Id);
    }

    /// <summary>エンジンを動かさずに、グラフを数ブロック処理して、レベルメーターのピークを返す。</summary>
    static float MeterPeak(GraphSession session, Guid meterId)
    {
        var nodes = session.Graph.Nodes.ToDictionary(n => n.Id, n => session.GetNode(n.Id)!);
        foreach (var node in nodes.Values) node.Prepare(Format);
        var plan = RenderPlan.Build(session.Graph, nodes, Format);
        var meter = (LevelMeterNode)nodes[meterId];
        meter.TakePeak(0);
        for (int i = 0; i < 5; i++) plan.Process(480);
        return meter.TakePeak(0);
    }

    [Fact]
    public void まとめても音は変わらず_接続はサブグラフのポートにつなぎ替わる()
    {
        var (session, tone, gain1, gain2, meter) = Chain();
        using var _ = session;
        Assert.InRange(MeterPeak(session, meter), 0.24f, 0.26f);

        var group = session.Group([gain1, gain2], "まとめ");

        Assert.Equal(3, session.Graph.Nodes.Count); // テスト信号、サブグラフ、メーター
        Assert.Equal(2, session.Graph.Connections.Count);
        Assert.Contains(new ConnectionModel(tone, "out1", group.Id, "in1"), session.Graph.Connections);
        Assert.Contains(new ConnectionModel(group.Id, "out1", meter, "in1"), session.Graph.Connections);
        Assert.IsType<SubgraphNode>(session.GetNode(group.Id));
        Assert.Null(((SubgraphNode)session.GetNode(group.Id)!).Error);
        Assert.InRange(MeterPeak(session, meter), 0.24f, 0.26f);
    }

    [Fact]
    public void ほどくと_元のノードと接続に戻り_音も同じ()
    {
        var (session, tone, gain1, gain2, meter) = Chain();
        using var _ = session;
        var before = session.Graph.Connections.ToHashSet();
        var group = session.Group([gain1, gain2]);

        var restored = session.Ungroup(group.Id);

        Assert.Equal([gain1, gain2], restored.OrderBy(i => i == gain1 ? 0 : 1));
        Assert.Equal(4, session.Graph.Nodes.Count);
        Assert.Equal(before, session.Graph.Connections.ToHashSet());
        Assert.InRange(MeterPeak(session, meter), 0.24f, 0.26f);
    }

    [Fact]
    public void サブグラフを含むプロジェクトを保存して読み込める_中の設定も残る()
    {
        var (session, _, gain1, gain2, meter) = Chain();
        using var _s = session;
        var group = session.Group([gain1, gain2]);

        var json = session.Save().ToJson();
        using var loaded = new GraphSession();
        var warnings = loaded.Load(ProjectDocument.FromJson(json));

        Assert.Empty(warnings);
        Assert.Equal(3, loaded.Graph.Nodes.Count);
        Assert.IsType<SubgraphNode>(loaded.GetNode(group.Id));
        Assert.InRange(MeterPeak(loaded, meter), 0.24f, 0.26f);
    }

    [Fact]
    public void サブグラフの中にサブグラフを入れられる()
    {
        var (session, _, gain1, gain2, meter) = Chain();
        using var _ = session;
        var inner = session.Group([gain1, gain2], "内側");
        var outer = session.Group([inner.Id], "外側");

        Assert.Equal(3, session.Graph.Nodes.Count);
        Assert.InRange(MeterPeak(session, meter), 0.24f, 0.26f);

        // 外側をほどいて、内側をほどくと、元に戻る
        Assert.Equal([inner.Id], session.Ungroup(outer.Id));
        session.Ungroup(inner.Id);
        Assert.Equal(4, session.Graph.Nodes.Count);
        Assert.InRange(MeterPeak(session, meter), 0.24f, 0.26f);
    }

    [Fact]
    public void MIDIも入口と出口を通る()
    {
        using var session = new GraphSession();
        var before = session.AddNode(MidiMonitorNode.TypeId, 0, 0);
        var convert = session.AddNode(MidiChannelNode.TypeId, 200, 0, new JsonObject { ["from"] = 1, ["to"] = 5 });
        var after = session.AddNode(MidiMonitorNode.TypeId, 400, 0);
        session.Connect(new(before.Id, "out", convert.Id, "in"));
        session.Connect(new(convert.Id, "out", after.Id, "in"));

        var group = session.Group([convert.Id]);
        var node = (SubgraphNode)session.GetNode(group.Id)!;
        node.Prepare(Format);

        var context = new ProcessContext(0, 0, 1, 1, 480) { Frames = 480, SampleRate = 48000 };
        context.MidiInputs[0].Add(new MidiMessage(0, 0x90, 60, 100)); // ch1 → ch5
        context.MidiInputs[0].Add(new MidiMessage(1, 0x91, 61, 100)); // ch2 → 捨てられる
        node.Process(context);

        Assert.Single(context.MidiOutputs[0].Messages.ToArray());
        Assert.Equal(0x94, context.MidiOutputs[0].Messages[0].Status);
    }

    [Fact]
    public void デバイスにつながるノードは_まとめられない()
    {
        using var session = new GraphSession();
        var tone = session.AddNode(TestToneNode.TypeId, 0, 0);
        var output = session.AddNode(AudioOutputNode.TypeId, 200, 0);
        session.Connect(new(tone.Id, "out1", output.Id, "in1"));

        var error = Assert.Throws<InvalidOperationException>(() => session.Group([output.Id]));
        Assert.Contains("デバイス", error.Message);
        Assert.Equal(2, session.Graph.Nodes.Count); // 何も変わっていない
    }
}
