// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Text.Json.Nodes;
using Tumiki.Audio.Nodes;
using Tumiki.Audio.Session;
using Tumiki.Core.Graph;

namespace Tumiki.Tests;

public class NodeClipboardTests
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

    [Fact]
    public void 選んだノードと_その間の接続だけを写す()
    {
        var (session, tone, gain, _) = Chain();
        using var _s = session;

        var clip = NodeClip.Capture(session, [tone, gain]);

        Assert.Equal(2, clip.Nodes.Count);
        // メーターへの接続は、選んでいないノードとの接続なので写さない
        Assert.Equal([new ConnectionModel(tone, "out1", gain, "in1")], clip.Connections);
    }

    [Fact]
    public void 貼り付けは_新しいIDでずらして置き_接続もつなぎ直し_元に戻せる()
    {
        var (session, tone, gain, _) = Chain();
        using var _s = session;
        session.SetNodeMode(gain, NodeMode.Bypass);
        var clip = NodeClip.FromJson(NodeClip.Capture(session, [tone, gain]).ToJson())!; // クリップボードを通したのと同じ
        var (nodes, connections) = clip.WithNewIds(40, 40);
        var command = new PasteNodesCommand(nodes, connections);

        session.History.Execute(command, session);

        Assert.Equal(5, session.Graph.Nodes.Count);
        var pastedGain = session.Graph.FindNode(command.NodeIds[1])!;
        Assert.NotEqual(gain, pastedGain.Id);
        Assert.Equal((240.0, 40.0), (pastedGain.X, pastedGain.Y));
        Assert.Equal(-6.0, pastedGain.Settings["gainDb"]!.GetValue<double>());
        Assert.Equal(NodeMode.Bypass, pastedGain.Mode);
        Assert.Contains(new ConnectionModel(command.NodeIds[0], "out1", command.NodeIds[1], "in1"), session.Graph.Connections);

        session.History.Undo(session);
        Assert.Equal(3, session.Graph.Nodes.Count);
        session.History.Redo(session);
        Assert.Equal(5, session.Graph.Nodes.Count);
        Assert.NotNull(session.Graph.FindNode(command.NodeIds[1]));
    }

    [Fact]
    public void 同じものを2回貼り付けても_IDがぶつからない()
    {
        var (session, tone, _, _) = Chain();
        using var _s = session;
        var clip = NodeClip.Capture(session, [tone]);

        for (int i = 1; i <= 2; i++)
        {
            var (nodes, connections) = clip.WithNewIds(40 * i, 40 * i);
            session.History.Execute(new PasteNodesCommand(nodes, connections), session);
        }

        Assert.Equal(5, session.Graph.Nodes.Count);
        Assert.Equal(5, session.Graph.Nodes.Select(n => n.Id).Distinct().Count());
    }

    [Fact]
    public void サブグラフを複製すると_中のノードのIDも振り直され_両方ほどける()
    {
        var (session, _, gain, meter) = Chain();
        using var _s = session;
        var group = session.Group([gain, meter], "まとめ");
        var (nodes, connections) = NodeClip.Capture(session, [group.Id]).WithNewIds(40, 40);
        session.History.Execute(new PasteNodesCommand(nodes, connections, "複製"), session);
        var copyId = nodes[0].Id;
        Assert.IsType<SubgraphNode>(session.GetNode(copyId));

        var restoredOriginal = session.Ungroup(group.Id);
        var restoredCopy = session.Ungroup(copyId);

        Assert.Equal(2, restoredCopy.Count);
        Assert.Empty(restoredOriginal.Intersect(restoredCopy));
        // 中の接続 (ゲイン → メーター) も、新しい ID でつながっている
        Assert.Contains(session.Graph.Connections, c => restoredCopy.Contains(c.SourceNodeId) && restoredCopy.Contains(c.TargetNodeId));
    }

    [Fact]
    public void 壊れたJSONは_nullになる()
    {
        Assert.Null(NodeClip.FromJson("{ not json"));
    }
}
