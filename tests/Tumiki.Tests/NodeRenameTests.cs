// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using Tumiki.Audio.Nodes;
using Tumiki.Audio.Session;

namespace Tumiki.Tests;

/// <summary>ノードの名前の変更。</summary>
public sealed class NodeRenameTests
{
    [Fact]
    public void 名前を変えて_元に戻して_やり直せる()
    {
        using var session = new GraphSession();
        var node = session.AddNode(GainNode.TypeId, 0, 0);
        var original = node.Name;

        session.History.Execute(new RenameNodeCommand(node.Id, original, "メイン"), session);
        Assert.Equal("メイン", node.Name);

        session.History.Undo(session);
        Assert.Equal(original, node.Name);

        session.History.Redo(session);
        Assert.Equal("メイン", node.Name);
    }

    [Fact]
    public void 前後の空白は取り_空の名前は断る()
    {
        using var session = new GraphSession();
        var node = session.AddNode(GainNode.TypeId, 0, 0);
        var original = node.Name;

        Assert.True(session.RenameNode(node.Id, "  ボーカル  "));
        Assert.Equal("ボーカル", node.Name);

        Assert.False(session.RenameNode(node.Id, "   "));
        Assert.False(session.RenameNode(node.Id, ""));
        Assert.Equal("ボーカル", node.Name);
        Assert.NotEqual(original, node.Name);
    }

    [Fact]
    public void ないノードは_例外になる()
    {
        using var session = new GraphSession();
        Assert.Throws<ArgumentException>(() => session.RenameNode(Guid.NewGuid(), "x"));
    }

    [Fact]
    public void 名前は_保存して読み戻しても残る()
    {
        using var session = new GraphSession();
        var node = session.AddNode(GainNode.TypeId, 0, 0);
        session.RenameNode(node.Id, "ドラム");

        var document = session.Save();
        using var reopened = new GraphSession();
        reopened.Load(document);

        Assert.Equal("ドラム", reopened.Graph.FindNode(node.Id)!.Name);
    }

    [Fact]
    public void 名前の変更は_変更ありの印になる()
    {
        using var session = new GraphSession();
        var node = session.AddNode(GainNode.TypeId, 0, 0);
        session.History.MarkSaved();
        Assert.False(session.History.IsModified);

        session.History.Execute(new RenameNodeCommand(node.Id, node.Name, "新しい名前"), session);

        Assert.True(session.History.IsModified);
    }
}
