// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Text.Json.Nodes;
using Tumiki.Audio.Nodes;
using Tumiki.Audio.Session;
using Tumiki.Core.Graph;
using Tumiki.Core.Project;

namespace Tumiki.Tests;

public class EditHistoryTests
{
    /// <summary>テスト信号 → ゲイン → レベルメーター。</summary>
    static (GraphSession Session, Guid Tone, Guid Gain, Guid Meter) Chain()
    {
        var session = new GraphSession();
        var tone = session.AddNode(TestToneNode.TypeId, 0, 0);
        var gain = session.AddNode(GainNode.TypeId, 200, 0, new JsonObject { ["gainDb"] = -6.0 });
        var meter = session.AddNode(LevelMeterNode.TypeId, 400, 0);
        Assert.Equal(ConnectionCheck.Ok, session.Connect(new(tone.Id, "out1", gain.Id, "in1")));
        Assert.Equal(ConnectionCheck.Ok, session.Connect(new(gain.Id, "out1", meter.Id, "in1")));
        return (session, tone.Id, gain.Id, meter.Id);
    }

    static string Shape(GraphSession session) => string.Join(";",
        session.Graph.Nodes.OrderBy(n => n.Id).Select(n => $"{n.Id}:{n.TypeId}:{n.Name}:{n.X},{n.Y}:{n.Settings.ToJsonString()}")
            .Concat(session.Graph.Connections.Select(c => c.ToString()).Order()));

    [Fact]
    public void ノードの追加を戻すと消え_やり直すと同じIDで戻る()
    {
        using var session = new GraphSession();
        var model = session.AddNode(GainNode.TypeId, 10, 20, new JsonObject { ["gainDb"] = -3.0 });
        session.History.Push(new AddNodeCommand(model.Id));

        Assert.True(session.History.Undo(session));
        Assert.Empty(session.Graph.Nodes);
        Assert.Null(session.GetNode(model.Id));

        Assert.True(session.History.Redo(session));
        var restored = Assert.Single(session.Graph.Nodes);
        Assert.Equal(model.Id, restored.Id);
        Assert.Equal((10.0, 20.0), (restored.X, restored.Y));
        Assert.Equal(-3.0, restored.Settings["gainDb"]!.GetValue<double>());
        Assert.IsType<GainNode>(session.GetNode(model.Id));
    }

    [Fact]
    public void 削除を戻すと_ノードと接続が元どおりになる()
    {
        var (session, _, gain, _) = Chain();
        using var _s = session;
        var before = Shape(session);

        session.History.Execute(new RemoveNodesCommand([gain]), session);
        Assert.Equal(2, session.Graph.Nodes.Count);
        Assert.Empty(session.Graph.Connections);

        session.History.Undo(session);
        Assert.Equal(before, Shape(session));

        session.History.Redo(session);
        Assert.Equal(2, session.Graph.Nodes.Count);
        Assert.Empty(session.Graph.Connections);
    }

    [Fact]
    public void 複数の削除で_削除するノードどうしの接続も戻る()
    {
        var (session, tone, gain, meter) = Chain();
        using var _s = session;
        var before = Shape(session);

        session.History.Execute(new RemoveNodesCommand([tone, gain, meter]), session);
        Assert.Empty(session.Graph.Nodes);

        session.History.Undo(session);
        Assert.Equal(before, Shape(session));
    }

    [Fact]
    public void 接続と付け替えを戻せる()
    {
        var (session, tone, gain, meter) = Chain();
        using var _s = session;
        var direct = new ConnectionModel(tone, "out1", meter, "in1");
        var old = new ConnectionModel(gain, "out1", meter, "in1");

        session.History.Execute(new ConnectionsCommand("接続の付け替え", [old], [direct]), session);
        Assert.Contains(direct, session.Graph.Connections);
        Assert.DoesNotContain(old, session.Graph.Connections);

        session.History.Undo(session);
        Assert.Contains(old, session.Graph.Connections);
        Assert.DoesNotContain(direct, session.Graph.Connections);
    }

    [Fact]
    public void 移動を戻せる()
    {
        var (session, tone, _, _) = Chain();
        using var _s = session;
        session.SetNodePosition(tone, 50, 60);
        session.History.Push(new MoveNodesCommand([(tone, 0, 0, 50, 60)]));

        session.History.Undo(session);
        Assert.Equal((0.0, 0.0), (session.Graph.FindNode(tone)!.X, session.Graph.FindNode(tone)!.Y));
        session.History.Redo(session);
        Assert.Equal((50.0, 60.0), (session.Graph.FindNode(tone)!.X, session.Graph.FindNode(tone)!.Y));
    }

    [Fact]
    public void 続けての設定の変更は1つにまとまり_時間が空くと別になる()
    {
        var (session, _, gain, _) = Chain();
        using var _s = session;
        long now = 0;
        NodeSettingsCommand Change(double db)
        {
            var settings = (JsonObject)session.Graph.FindNode(gain)!.Settings.DeepClone();
            settings["gainDb"] = db;
            return new NodeSettingsCommand(gain, session.Graph.FindNode(gain)!.Settings, settings, () => now);
        }
        double Db() => session.Graph.FindNode(gain)!.Settings["gainDb"]!.GetValue<double>();

        session.History.Execute(Change(-5), session);
        now += 300;
        session.History.Execute(Change(-4), session);
        now += 300;
        session.History.Execute(Change(-3), session);
        now += 5000;
        session.History.Execute(Change(0), session);

        session.History.Undo(session);
        Assert.Equal(-3.0, Db());
        session.History.Undo(session);
        Assert.Equal(-6.0, Db());
        Assert.False(session.History.CanUndo);
    }

    [Fact]
    public void 設定でポートが減って外れた接続は_戻すとつなぎ直される()
    {
        using var session = new GraphSession();
        var tone = session.AddNode(TestToneNode.TypeId, 0, 0);
        var mixer = session.AddNode(MixerNode.TypeId, 200, 0, new JsonObject { ["inputs"] = 4 });
        var connection = new ConnectionModel(tone.Id, "out1", mixer.Id, "in4_1");
        Assert.Equal(ConnectionCheck.Ok, session.Connect(connection));

        var settings = (JsonObject)mixer.Settings.DeepClone();
        settings["inputs"] = 2;
        session.History.Execute(new NodeSettingsCommand(mixer.Id, mixer.Settings, settings), session);
        Assert.DoesNotContain(connection, session.Graph.Connections);

        session.History.Undo(session);
        Assert.Equal(4, session.Graph.FindNode(mixer.Id)!.Settings["inputs"]!.GetValue<int>());
        Assert.Contains(connection, session.Graph.Connections);
    }

    [Fact]
    public void まとめるを戻してやり直すと_同じIDのサブグラフになる()
    {
        var (session, tone, gain, meter) = Chain();
        using var _s = session;
        var before = Shape(session);
        var command = new GroupCommand([gain]);
        session.History.Execute(command, session);
        var groupId = command.GroupId!.Value;
        Assert.IsType<SubgraphNode>(session.GetNode(groupId));

        session.History.Undo(session);
        Assert.Equal(before, Shape(session));

        session.History.Redo(session);
        Assert.IsType<SubgraphNode>(session.GetNode(groupId));
        Assert.Contains(new ConnectionModel(tone, "out1", groupId, "in1"), session.Graph.Connections);
        Assert.Contains(new ConnectionModel(groupId, "out1", meter, "in1"), session.Graph.Connections);
    }

    [Fact]
    public void ほどくを戻すと_同じIDと名前と位置のサブグラフに戻る()
    {
        var (session, _, gain, _) = Chain();
        using var _s = session;
        var group = session.Group([gain], "まとめ");
        session.SetNodePosition(group.Id, 123, 456);
        var before = session.Graph.Connections.ToHashSet();

        session.History.Execute(new UngroupCommand(group.Id), session);
        Assert.Null(session.Graph.FindNode(group.Id));

        session.History.Undo(session);
        var restored = session.Graph.FindNode(group.Id)!;
        Assert.Equal("まとめ", restored.Name);
        Assert.Equal((123.0, 456.0), (restored.X, restored.Y));
        Assert.Equal(before, session.Graph.Connections.ToHashSet());
    }

    [Fact]
    public void 変更の印は_保存した状態に戻ると消える()
    {
        var (session, tone, _, _) = Chain();
        using var _s = session;
        Assert.False(session.History.IsModified);
        session.History.Push(new MoveNodesCommand([(tone, 0, 0, 1, 1)]));
        Assert.True(session.History.IsModified);
        session.History.MarkSaved();
        Assert.False(session.History.IsModified);
        session.History.Undo(session);
        Assert.True(session.History.IsModified);
        session.History.Redo(session);
        Assert.False(session.History.IsModified);
    }

    [Fact]
    public void 新しい操作を積むと_やり直しは消え_読み込みで履歴が消える()
    {
        var (session, tone, _, _) = Chain();
        using var _s = session;
        session.History.Push(new MoveNodesCommand([(tone, 0, 0, 1, 1)]));
        session.History.Undo(session);
        Assert.True(session.History.CanRedo);
        session.History.Push(new MoveNodesCommand([(tone, 0, 0, 2, 2)]));
        Assert.False(session.History.CanRedo);

        session.Load(new ProjectDocument());
        Assert.False(session.History.CanUndo);
        Assert.False(session.History.IsModified);
    }

    [Fact]
    public void 失敗した取り消しは_履歴に残る()
    {
        var (session, _, _, _) = Chain();
        using var _s = session;
        session.History.Push(new AddNodeCommand(Guid.NewGuid())); // ないノード
        Assert.Throws<ArgumentException>(() => session.History.Undo(session));
        Assert.True(session.History.CanUndo);
    }
}
