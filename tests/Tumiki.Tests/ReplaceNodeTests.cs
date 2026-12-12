// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using Tumiki.Audio.Nodes;
using Tumiki.Audio.Session;
using Tumiki.Core.Graph;
using Tumiki.Core.Project;

namespace Tumiki.Tests;

/// <summary>ノードの差し替え (ポートの引き継ぎ、元に戻す)。</summary>
public sealed class ReplaceNodeTests
{
    static PortInfo AIn(string id, string name) => PortInfo.AudioIn(id, name);

    static PortInfo AOut(string id, string name) => PortInfo.AudioOut(id, name);

    // ---- PortMapper ----

    [Fact]
    public void ポートは_種類と向きと名前が同じものへ対応する()
    {
        PortInfo[] old = [PortInfo.MidiIn("midi", "MIDI"), AIn("in1", "1"), AIn("in2", "2"), AOut("out1", "1"), AOut("out2", "2")];
        PortInfo[] next = [AOut("o2", "2"), AOut("o1", "1"), AIn("i2", "2"), AIn("i1", "1"), PortInfo.MidiIn("m", "MIDI")];

        var map = PortMapper.Map(old, next);

        Assert.Equal("m", map["midi"]);
        Assert.Equal("i1", map["in1"]);
        Assert.Equal("i2", map["in2"]);
        Assert.Equal("o1", map["out1"]);
        Assert.Equal("o2", map["out2"]);
    }

    [Fact]
    public void 名前が合わないポートは_同じ種類と向きの中の順番で対応する()
    {
        PortInfo[] old = [AIn("in1", "L"), AIn("in2", "R"), AOut("out1", "L"), AOut("out2", "R")];
        PortInfo[] next = [AIn("a", "入力 1"), AIn("b", "入力 2"), AOut("x", "出力 1"), AOut("y", "出力 2")];

        var map = PortMapper.Map(old, next);

        Assert.Equal(("a", "b", "x", "y"), (map["in1"], map["in2"], map["out1"], map["out2"]));
    }

    [Fact]
    public void 新しいポートが足りないときは_対応しない_種類や向きが違うものとは対応しない()
    {
        PortInfo[] old = [AIn("in1", "1"), AIn("in2", "2"), PortInfo.MidiIn("midi", "MIDI"), AOut("out1", "1")];
        PortInfo[] next = [AIn("i1", "1"), AOut("o1", "1")]; // 入力は 1 つ、MIDI なし

        var map = PortMapper.Map(old, next);

        Assert.Equal("i1", map["in1"]);
        Assert.Null(map["in2"]);
        Assert.Null(map["midi"]);
        Assert.Equal("o1", map["out1"]);
    }

    [Fact]
    public void 新しいポートは_1つの古いポートにしか対応しない()
    {
        PortInfo[] old = [AIn("a", "1"), AIn("b", "1")]; // 同じ名前が 2 つ
        PortInfo[] next = [AIn("x", "1")];

        var map = PortMapper.Map(old, next);

        Assert.Equal("x", map["a"]);
        Assert.Null(map["b"]);
    }

    // ---- 差し替えの処理 ----

    /// <summary>テスト信号 → ゲイン → レベルメーター (ゲインを、別のノードに差し替える)。</summary>
    static (GraphSession Session, NodeModel Tone, NodeModel Gain, NodeModel Meter) Build()
    {
        var session = new GraphSession();
        var tone = session.AddNode(TestToneNode.TypeId, 0, 0);
        var gain = session.AddNode(GainNode.TypeId, 200, 0);
        var meter = session.AddNode(LevelMeterNode.TypeId, 400, 0);
        session.Connect(new ConnectionModel(tone.Id, "out1", gain.Id, "in1"));
        session.Connect(new ConnectionModel(gain.Id, "out1", meter.Id, "in1"));
        return (session, tone, gain, meter);
    }

    static NodeDocument Replacement(NodeModel old, string typeId, string name) => new()
    {
        Id = old.Id,
        TypeId = typeId,
        Name = name,
        X = old.X,
        Y = old.Y,
        Settings = [],
        Mode = old.Mode,
    };

    [Fact]
    public void 差し替えても_ID_位置_つなぎ先は残り_種類と名前が変わる()
    {
        var (session, tone, gain, meter) = Build();
        using var _ = session;
        var command = new ReplaceNodeCommand(gain.Id, Replacement(gain, LevelMeterNode.TypeId, "メーター 2"));

        session.History.Execute(command, session);

        var replaced = session.Graph.FindNode(gain.Id)!;
        Assert.Equal((LevelMeterNode.TypeId, "メーター 2", 200.0), (replaced.TypeId, replaced.Name, replaced.X));
        Assert.IsType<LevelMeterNode>(session.GetNode(gain.Id));
        Assert.Contains(new ConnectionModel(tone.Id, "out1", gain.Id, "in1"), session.Graph.Connections);
        Assert.Contains(new ConnectionModel(gain.Id, "out1", meter.Id, "in1"), session.Graph.Connections);
        Assert.Equal(0, command.DroppedConnections);
    }

    [Fact]
    public void 対応するポートがなければ_その接続は外れ_数が分かる()
    {
        var (session, tone, gain, _) = Build();
        using var _ = session;
        // 入出力のない、ポートの違うノード (コメント) への差し替え: つなぎ先がない
        var command = new ReplaceNodeCommand(gain.Id, Replacement(gain, CommentNode.TypeId, "メモ"));

        session.History.Execute(command, session);

        Assert.Equal(2, command.DroppedConnections);
        Assert.DoesNotContain(session.Graph.Connections, c => c.SourceNodeId == gain.Id || c.TargetNodeId == gain.Id);
        Assert.NotNull(session.Graph.FindNode(tone.Id));
    }

    [Fact]
    public void 取り消しで_元の種類と設定と接続に戻り_やり直せる()
    {
        var (session, tone, gain, meter) = Build();
        using var _ = session;
        // 元のゲインに、変えた設定を持たせておく
        var changed = (System.Text.Json.Nodes.JsonObject)gain.Settings.DeepClone();
        changed["gainDb"] = -9.0;
        session.UpdateNodeSettings(gain.Id, changed);
        var command = new ReplaceNodeCommand(gain.Id, Replacement(gain, LevelMeterNode.TypeId, "メーター 2"));
        session.History.Execute(command, session);

        session.History.Undo(session);

        var restored = session.Graph.FindNode(gain.Id)!;
        Assert.Equal(GainNode.TypeId, restored.TypeId);
        Assert.Equal(-9.0, NodeSettings.GetDouble(restored.Settings, "gainDb", 0));
        Assert.IsType<GainNode>(session.GetNode(gain.Id));
        Assert.Contains(new ConnectionModel(tone.Id, "out1", gain.Id, "in1"), session.Graph.Connections);
        Assert.Contains(new ConnectionModel(gain.Id, "out1", meter.Id, "in1"), session.Graph.Connections);

        session.History.Redo(session);
        Assert.Equal(LevelMeterNode.TypeId, session.Graph.FindNode(gain.Id)!.TypeId);
        Assert.Contains(new ConnectionModel(gain.Id, "out1", meter.Id, "in1"), session.Graph.Connections);
    }

    [Fact]
    public void モードも引き継ぎ_変更ありの印になる()
    {
        var (session, _, gain, _) = Build();
        using var _ = session;
        session.SetNodeMode(gain.Id, NodeMode.Mute);
        session.History.MarkSaved();

        session.History.Execute(new ReplaceNodeCommand(gain.Id, Replacement(gain, LevelMeterNode.TypeId, "x")), session);

        Assert.Equal(NodeMode.Mute, session.Graph.FindNode(gain.Id)!.Mode);
        Assert.True(session.History.IsModified);
    }

    [Fact]
    public void ないノードの差し替えは_例外になる()
    {
        using var session = new GraphSession();
        var command = new ReplaceNodeCommand(Guid.NewGuid(), new NodeDocument { TypeId = GainNode.TypeId, Name = "x", Settings = [] });
        Assert.Throws<InvalidOperationException>(() => command.Redo(session));
    }
}
