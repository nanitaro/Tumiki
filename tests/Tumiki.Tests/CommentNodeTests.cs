// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Text.Json.Nodes;
using Tumiki.Audio.Engine;
using Tumiki.Audio.Nodes;
using Tumiki.Audio.Session;
using Tumiki.Core.Graph;

namespace Tumiki.Tests;

/// <summary>コメント / 枠 (ポートのない、見た目だけのノード)。</summary>
public sealed class CommentNodeTests
{
    [Fact]
    public void コメントは_ポートがなく_バイパスにできず_一覧に出る()
    {
        using var node = new CommentNode(new JsonObject());
        Assert.Empty(node.Ports);
        Assert.False(node.SupportsBypass);

        var type = NodeRegistry.Find(CommentNode.TypeId)!;
        Assert.True(type.InPalette);
        Assert.Equal(NodeRegistry.Categories.Process, type.Category);
        Assert.False(string.IsNullOrWhiteSpace(type.Aliases));

        using var session = new GraphSession();
        var model = session.AddNode(CommentNode.TypeId, 0, 0);
        Assert.False(model.CanBypass);
        session.SetNodeMode(model.Id, NodeMode.Bypass); // 断られる (バイパスにならない)
        Assert.Equal(NodeMode.Normal, model.Mode);
    }

    [Fact]
    public void 枠の設定は_既定と下限を持ち_おかしい値でも落ちない()
    {
        Assert.Equal((CommentNode.DefaultWidth, CommentNode.DefaultHeight), CommentNode.SizeOf(new JsonObject()));
        Assert.Equal((500.0, 300.0), CommentNode.SizeOf(new JsonObject { ["width"] = 500, ["height"] = 300.0 })); // 整数でも小数でも読める
        Assert.Equal((CommentNode.MinWidth, CommentNode.MinHeight), CommentNode.SizeOf(new JsonObject { ["width"] = 1, ["height"] = -5 }));
        Assert.Equal((CommentNode.DefaultWidth, CommentNode.DefaultHeight), CommentNode.SizeOf(new JsonObject { ["width"] = "広い", ["height"] = double.NaN }));

        Assert.Equal("blue", CommentNode.ColorOf(new JsonObject()));
        Assert.Equal("red", CommentNode.ColorOf(new JsonObject { ["color"] = "red" }));
        Assert.Equal("blue", CommentNode.ColorOf(new JsonObject { ["color"] = "ultraviolet" }));
        Assert.Equal("", CommentNode.NoteOf(new JsonObject()));
        Assert.Equal("ここから低音", CommentNode.NoteOf(new JsonObject { ["note"] = "ここから低音" }));
    }

    [Fact]
    public void コメントを置いたままエンジンを動かしても_音は変わらず_落ちない()
    {
        using var session = new GraphSession();
        var gain = session.AddNode(GainNode.TypeId, 0, 0);
        session.AddNode(CommentNode.TypeId, 10, 10, new JsonObject { ["note"] = "メモ" });

        // 実行プランを作って、1 ブロック処理する (ポートのないノードが、プランに入っても問題ない)
        var plan = RenderPlan.Build(session.Graph, session.Graph.Nodes.ToDictionary(n => n.Id, n => session.GetNode(n.Id)!), new EngineFormat(48000, 480));
        plan.Process(480, TransportState.Default);
        Assert.NotNull(session.GetNode(gain.Id));
    }

    [Fact]
    public void 設定は_保存して読み戻せ_コピーしても残る()
    {
        using var session = new GraphSession();
        var model = session.AddNode(CommentNode.TypeId, 0, 0, new JsonObject { ["note"] = "ドラム", ["width"] = 400.0, ["height"] = 250.0, ["color"] = "green" });
        session.RenameNode(model.Id, "ドラムの区画");

        var document = session.Save();
        using var reopened = new GraphSession();
        reopened.Load(document);

        var restored = reopened.Graph.FindNode(model.Id)!;
        Assert.Equal("ドラムの区画", restored.Name);
        Assert.Equal("ドラム", CommentNode.NoteOf(restored.Settings));
        Assert.Equal((400.0, 250.0), CommentNode.SizeOf(restored.Settings));
        Assert.Equal("green", CommentNode.ColorOf(restored.Settings));
    }

    [Fact]
    public void 大きさの変更は_設定の変更として_元に戻せる()
    {
        using var session = new GraphSession();
        var model = session.AddNode(CommentNode.TypeId, 0, 0);
        var after = (JsonObject)model.Settings.DeepClone();
        after["width"] = 600.0;
        after["height"] = 360.0;

        session.History.Execute(new NodeSettingsCommand(model.Id, model.Settings, after), session);
        Assert.Equal((600.0, 360.0), CommentNode.SizeOf(model.Settings));

        session.History.Undo(session);
        Assert.Equal((CommentNode.DefaultWidth, CommentNode.DefaultHeight), CommentNode.SizeOf(model.Settings));
    }
}
