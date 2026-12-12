// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Text.Json.Nodes;
using Tumiki.Audio.Control;
using Tumiki.Audio.Engine;
using Tumiki.Audio.Nodes;
using Tumiki.Audio.Session;
using Tumiki.Core.Graph;
using Tumiki.Core.Project;

namespace Tumiki.Tests;

/// <summary>パフォーマンス画面を支える部分 (保存、区画の並び、操作の反映)。画面そのものは、画面で確かめる。</summary>
public sealed class PerformanceTests
{
    static PerformanceTile Tile(string kind, Guid? node = null, string? key = null, int span = 1) =>
        new() { Kind = kind, NodeId = node ?? Guid.NewGuid(), ParameterKey = key, Span = span };

    // ---- 保存 ----

    [Fact]
    public void 区画は_保存して読み戻せる()
    {
        using var session = new GraphSession();
        var gain = session.AddNode(GainNode.TypeId, 0, 0);
        var settings = new PerformanceSettings
        {
            Tiles =
            [
                new() { Kind = PerformanceTileKinds.Gain, NodeId = gain.Id, Title = "ボーカル", Span = 2 },
                new() { Kind = PerformanceTileKinds.Parameter, NodeId = gain.Id, ParameterKey = "Threshold" },
            ],
        };
        session.SetPerformance(settings);

        var json = session.Save().ToJson();
        using var loaded = new GraphSession();
        Assert.Empty(loaded.Load(ProjectDocument.FromJson(json)));

        Assert.Equal(2, loaded.Performance.Tiles.Count);
        var first = loaded.Performance.Tiles[0];
        Assert.Equal(PerformanceTileKinds.Gain, first.Kind);
        Assert.Equal(gain.Id, first.NodeId);
        Assert.Equal("ボーカル", first.Title);
        Assert.Equal(2, first.Span);
        Assert.Equal("Threshold", loaded.Performance.Tiles[1].ParameterKey);
        Assert.Equal(settings.Tiles[0].Id, first.Id);
    }

    [Fact]
    public void 項目のない古いファイルは_区画なし()
    {
        using var session = new GraphSession();
        var node = JsonNode.Parse(session.Save().ToJson())!.AsObject();
        node.Remove("performance");

        using var loaded = new GraphSession();
        Assert.Empty(loaded.Load(ProjectDocument.FromJson(node.ToJsonString())));

        Assert.Empty(loaded.Performance.Tiles);
    }

    [Fact]
    public void 知らない種類の区画があっても_読み込めて_ファイルには残る()
    {
        using var session = new GraphSession();
        session.SetPerformance(new PerformanceSettings { Tiles = [Tile("future-kind"), Tile(PerformanceTileKinds.Mute)] });

        using var loaded = new GraphSession();
        Assert.Empty(loaded.Load(ProjectDocument.FromJson(session.Save().ToJson())));

        Assert.Equal(2, loaded.Performance.Tiles.Count);
        Assert.False(PerformanceTileKinds.IsKnown(loaded.Performance.Tiles[0].Kind));
        Assert.True(PerformanceTileKinds.IsKnown(loaded.Performance.Tiles[1].Kind));
    }

    // ---- 区画の並び ----

    [Fact]
    public void 区画の追加_削除_並べ替え_幅の変更()
    {
        List<PerformanceTile> tiles = [];
        var a = Tile(PerformanceTileKinds.Gain);
        var b = Tile(PerformanceTileKinds.Mute, span: 9);
        var c = Tile(PerformanceTileKinds.Bypass, span: 0);
        PerformanceLayout.Add(tiles, a);
        PerformanceLayout.Add(tiles, b);
        PerformanceLayout.Add(tiles, c);
        Assert.Equal([1, 3, 1], tiles.Select(t => t.Span));              // 幅は範囲 (1〜3) に収まる

        Assert.True(PerformanceLayout.Move(tiles, 2, 0));
        Assert.Equal([c.Id, a.Id, b.Id], tiles.Select(t => t.Id));
        Assert.False(PerformanceLayout.Move(tiles, 1, 1));               // 同じ位置
        Assert.False(PerformanceLayout.Move(tiles, -1, 0));              // 範囲の外
        Assert.False(PerformanceLayout.Move(tiles, 0, 3));
        Assert.Equal([c.Id, a.Id, b.Id], tiles.Select(t => t.Id));

        Assert.True(PerformanceLayout.SetSpan(tiles, a.Id, 2));
        Assert.Equal(2, a.Span);
        Assert.True(PerformanceLayout.SetSpan(tiles, a.Id, 100));
        Assert.Equal(3, a.Span);
        Assert.False(PerformanceLayout.SetSpan(tiles, Guid.NewGuid(), 2));

        Assert.True(PerformanceLayout.Remove(tiles, a.Id));
        Assert.False(PerformanceLayout.Remove(tiles, a.Id));
        Assert.Equal([c.Id, b.Id], tiles.Select(t => t.Id));
    }

    [Fact]
    public void ドラッグでの入れ替え_先頭を末尾へ_末尾を先頭へ_ほかの区画の順番は保たれる()
    {
        var a = Tile(PerformanceTileKinds.Gain);
        var b = Tile(PerformanceTileKinds.Mute);
        var c = Tile(PerformanceTileKinds.Bypass);
        var d = Tile(PerformanceTileKinds.Loudness);
        List<PerformanceTile> tiles = [a, b, c, d];

        // 「落とした先の区画の位置」へ動かす (画面の DropTile が使う Move と同じ)
        Assert.True(PerformanceLayout.Move(tiles, 0, 3));
        Assert.Equal([b.Id, c.Id, d.Id, a.Id], tiles.Select(t => t.Id));
        Assert.True(PerformanceLayout.Move(tiles, 3, 0));
        Assert.Equal([a.Id, b.Id, c.Id, d.Id], tiles.Select(t => t.Id));
        Assert.True(PerformanceLayout.Move(tiles, 1, 2));       // 隣と入れ替わる
        Assert.Equal([a.Id, c.Id, b.Id, d.Id], tiles.Select(t => t.Id));
        Assert.False(PerformanceLayout.Move(tiles, 2, 2));      // 自分自身の上に落としても、何も起きない
    }
    // ---- 操作の反映 ----

    [Fact]
    public void ゲインの区画は_ゲインのノードの設定へ反映され_メイン画面へ知らされる()
    {
        using var session = new GraphSession();
        var gain = session.AddNode(GainNode.TypeId, 0, 0);
        var changed = new List<Guid>();
        session.ControlChangedNode += (_, id) => changed.Add(id);
        session.History.MarkSaved();

        Assert.True(session.ControlNode(ControlKind.Gain, gain.Id, -12.34));

        Assert.Equal(-12.3, NodeSettings.GetDouble(session.Graph.FindNode(gain.Id)!.Settings, "gainDb", 0));
        Assert.Equal([gain.Id], changed);
        Assert.True(session.History.IsModified);               // 変更あり (保存の確認が出る)
        Assert.False(session.History.CanUndo);                 // 取り消しには積まない (外部操作と同じ)
    }

    [Fact]
    public void ミュートとバイパスの区画は_切り替えと入れる切るができる()
    {
        using var session = new GraphSession();
        var gain = session.AddNode(GainNode.TypeId, 0, 0);

        Assert.True(session.ControlNode(ControlKind.Mute, gain.Id, ControlCommand.Toggle));
        Assert.Equal(NodeMode.Mute, session.Graph.FindNode(gain.Id)!.Mode);
        Assert.True(session.ControlNode(ControlKind.Mute, gain.Id, ControlCommand.Toggle));
        Assert.Equal(NodeMode.Normal, session.Graph.FindNode(gain.Id)!.Mode);
        Assert.True(session.ControlNode(ControlKind.Bypass, gain.Id, 1));      // 入れる
        Assert.Equal(NodeMode.Bypass, session.Graph.FindNode(gain.Id)!.Mode);
        Assert.False(session.ControlNode(ControlKind.Bypass, gain.Id, 1));     // すでに入っている: 変わらない
        Assert.True(session.ControlNode(ControlKind.Bypass, gain.Id, 0));      // 切る
        Assert.Equal(NodeMode.Normal, session.Graph.FindNode(gain.Id)!.Mode);
    }

    [Fact]
    public void 区画が指すノードがなければ_何も起きず_例外にならない()
    {
        using var session = new GraphSession();
        Assert.False(session.ControlNode(ControlKind.Gain, Guid.NewGuid(), -3));
        Assert.False(session.ControlNode(ControlKind.Mute, Guid.NewGuid(), ControlCommand.Toggle));
        Assert.False(session.SetEffectParameter(Guid.NewGuid(), "Threshold", -20));
    }

    [Fact]
    public void エフェクトのつまみの区画は_設定のparamsへ書き_範囲に収める()
    {
        using var session = new GraphSession();
        var node = session.AddNode("fx.compressor", 0, 0);
        var effect = (EffectNode)session.GetNode(node.Id)!;
        var threshold = effect.Parameters.First(p => p.Name == "Threshold");

        Assert.True(session.SetEffectParameter(node.Id, "Threshold", -24));
        var values = (JsonObject)session.Graph.FindNode(node.Id)!.Settings["params"]!;
        Assert.Equal(-24, values["Threshold"]!.GetValue<double>(), 3);
        Assert.Equal(-24, threshold.Value, 3);                                   // エフェクトにも反映される (作り直さない)
        Assert.Same(effect, session.GetNode(node.Id));

        Assert.True(session.SetEffectParameter(node.Id, "Threshold", 9999));     // 範囲の外は、範囲の上限に収める
        Assert.Equal(threshold.Maximum, ((JsonObject)session.Graph.FindNode(node.Id)!.Settings["params"]!)["Threshold"]!.GetValue<double>(), 3);
    }

    [Fact]
    public void エフェクトのMixはmixへ書く_メーターと知らないつまみは断る()
    {
        using var session = new GraphSession();
        var node = session.AddNode("fx.compressor", 0, 0);

        Assert.True(session.SetEffectParameter(node.Id, "Mix", 0.4));
        Assert.Equal(0.4, session.Graph.FindNode(node.Id)!.Settings["mix"]!.GetValue<double>(), 3);
        Assert.True(session.SetEffectParameter(node.Id, "Mix", 5));
        Assert.Equal(1.0, session.Graph.FindNode(node.Id)!.Settings["mix"]!.GetValue<double>(), 3);

        Assert.False(session.SetEffectParameter(node.Id, "Gain Reduction", -6));   // メーター (読み取り専用)
        Assert.False(session.SetEffectParameter(node.Id, "ないつまみ", 1));
    }

    [Fact]
    public void パッチを切り替えても_区画は消えず_同じIDのノードを指し続ける()
    {
        using var session = new GraphSession();
        var gain = session.AddNode(GainNode.TypeId, 0, 0);
        var onlyHere = session.AddNode(TestToneNode.TypeId, 100, 0);
        session.AddPatch();                                          // パッチ 2 (今) = 写し
        session.SetPerformance(new PerformanceSettings
        {
            Tiles = [Tile(PerformanceTileKinds.Gain, gain.Id), Tile(PerformanceTileKinds.Mute, onlyHere.Id)],
        });
        session.RemoveNode(onlyHere.Id);                             // パッチ 2 からは、テスト信号を外す

        Assert.NotNull(session.Graph.FindNode(gain.Id));
        Assert.Null(session.Graph.FindNode(onlyHere.Id));            // このパッチにはない (区画は「ない」と判定される)
        Assert.Equal(2, session.Performance.Tiles.Count);            // 区画は、消えない

        session.SwitchPatch(0);                                      // パッチ 1 へ戻る: テスト信号がある
        Assert.NotNull(session.Graph.FindNode(onlyHere.Id));
        Assert.Equal(2, session.Performance.Tiles.Count);
        Assert.True(session.ControlNode(ControlKind.Mute, onlyHere.Id, ControlCommand.Toggle));
    }

    [Fact]
    public void メーターのピークは_設定欄用と画面用で_奪い合わない()
    {
        var node = new LevelMeterNode(new JsonObject { ["channels"] = 1 });
        var input = new float[64];
        var output = new float[64];
        Array.Fill(input, 0.5f);
        var context = new ProcessContext(1, 1, 0, 0, 64) { Frames = 64, SampleRate = 48000 };
        context.AudioInputs[0] = input;
        context.AudioOutputs[0] = output;
        node.Process(context);

        Assert.Equal(0.5f, node.TakePeak(0), 3);                      // 設定欄が読んで、0 に戻す
        Assert.Equal(0.5f, node.TakeViewPeak(0), 3);                  // 画面用は、まだ持っている
        Assert.Equal(0f, node.TakeViewPeak(0));
        Assert.Equal(0f, node.TakePeak(0));
    }
}
