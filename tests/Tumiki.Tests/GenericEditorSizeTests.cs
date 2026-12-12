// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Text.Json.Nodes;
using Tumiki.Audio.Nodes;
using Tumiki.Audio.Session;
using Tumiki.Core.Project;

namespace Tumiki.Tests;

/// <summary>汎用エディタの窓の大きさを、ノードごとにプロジェクトへ覚える部分。窓の高さの合わせ方は、画面で確かめる。</summary>
public sealed class GenericEditorSizeTests
{
    static GraphSession Reload(GraphSession session)
    {
        var loaded = new GraphSession();
        Assert.Empty(loaded.Load(ProjectDocument.FromJson(session.Save().ToJson())));
        return loaded;
    }

    [Fact]
    public void 大きさは_ノードごとに保存して読み戻せる()
    {
        using var session = new GraphSession();
        var a = session.AddNode(GainNode.TypeId, 0, 0);
        var b = session.AddNode(GainNode.TypeId, 100, 0);
        session.SetGenericEditorSize(a.Id, 400, 180);

        using var loaded = Reload(session);

        var size = loaded.GetGenericEditorSize(a.Id);
        Assert.NotNull(size);
        Assert.Equal(400, size.Width);
        Assert.Equal(180, size.Height);
        Assert.Null(loaded.GetGenericEditorSize(b.Id)); // 変えていないノードは、初期の大きさで開く
    }

    [Fact]
    public void 消したノードの大きさは_保存しない()
    {
        using var session = new GraphSession();
        var gain = session.AddNode(GainNode.TypeId, 0, 0);
        session.SetGenericEditorSize(gain.Id, 400, 180);
        session.RemoveNode(gain.Id);

        Assert.Empty(session.Save().GenericEditorSizes);
    }

    [Fact]
    public void ほかのパッチにだけあるノードの大きさは_残す()
    {
        using var session = new GraphSession();
        var gain = session.AddNode(GainNode.TypeId, 0, 0);
        session.SetGenericEditorSize(gain.Id, 400, 180);
        session.AddPatch(); // パッチ 1 (ゲインあり) を残して、パッチ 2 へ
        session.RemoveNode(gain.Id);

        Assert.True(session.Save().GenericEditorSizes.ContainsKey(gain.Id));
    }

    [Fact]
    public void 項目のない古いファイルは_覚えた大きさなし()
    {
        using var session = new GraphSession();
        var gain = session.AddNode(GainNode.TypeId, 0, 0);
        session.SetGenericEditorSize(gain.Id, 400, 180);
        var node = JsonNode.Parse(session.Save().ToJson())!.AsObject();
        node.Remove("genericEditorSizes");

        using var loaded = new GraphSession();
        Assert.Empty(loaded.Load(ProjectDocument.FromJson(node.ToJsonString())));

        Assert.Empty(loaded.GenericEditorSizes);
    }

    [Fact]
    public void 新規にすると_覚えた大きさは消える()
    {
        using var session = new GraphSession();
        var gain = session.AddNode(GainNode.TypeId, 0, 0);
        session.SetGenericEditorSize(gain.Id, 400, 180);

        session.New();

        Assert.Empty(session.GenericEditorSizes);
    }

    [Theory]
    [InlineData(double.NaN, 180)]
    [InlineData(400, double.PositiveInfinity)]
    [InlineData(0, 180)]
    [InlineData(400, -1)]
    public void 使えない値は_覚えない(double width, double height)
    {
        using var session = new GraphSession();
        var gain = session.AddNode(GainNode.TypeId, 0, 0);
        session.History.Clear();

        session.SetGenericEditorSize(gain.Id, width, height);

        Assert.Null(session.GetGenericEditorSize(gain.Id));
        Assert.False(session.History.IsModified);
    }

    [Fact]
    public void ファイルの使えない値は_読み込まない()
    {
        using var session = new GraphSession();
        var gain = session.AddNode(GainNode.TypeId, 0, 0);
        var document = session.Save();
        document.GenericEditorSizes[gain.Id] = new EditorWindowSize { Width = 0, Height = 180 };

        using var loaded = new GraphSession();
        Assert.Empty(loaded.Load(document));

        Assert.Null(loaded.GetGenericEditorSize(gain.Id));
    }

    [Fact]
    public void 大きさを変えると変更ありになり_同じ大きさでは変わらない()
    {
        using var session = new GraphSession();
        var gain = session.AddNode(GainNode.TypeId, 0, 0);
        session.History.Clear();

        session.SetGenericEditorSize(gain.Id, 400, 180);
        Assert.True(session.History.IsModified);

        session.History.MarkSaved();
        session.SetGenericEditorSize(gain.Id, 400, 180); // 窓を動かしただけ (大きさは同じ)
        Assert.False(session.History.IsModified);
    }
}
