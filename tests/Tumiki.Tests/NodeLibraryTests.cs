// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using Tumiki.Audio.Nodes;
using Tumiki.Core.Plugins;
using Tumiki.Plugins;

namespace Tumiki.Tests;

/// <summary>ノード一覧の改善 (分類の絞り込み、お気に入り、最近使った順)。</summary>
public sealed class NodeLibraryTests : IDisposable
{
    readonly string _folder;

    public NodeLibraryTests()
    {
        _folder = Path.Combine(AppContext.BaseDirectory, "NodeLibraryTests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_folder);
    }

    public void Dispose()
    {
        if (Directory.Exists(_folder) && Path.GetFullPath(_folder).StartsWith(AppContext.BaseDirectory, StringComparison.OrdinalIgnoreCase))
            Directory.Delete(_folder, recursive: true);
    }

    NodeMetaStore Meta() => new(Path.Combine(_folder, "nodemeta.json"));

    static NodeTypeInfo Node(string id, string category = "分類 A") => new(id, "名前 " + id, category, _ => throw new NotSupportedException());

    // ---- 付属のノードの分類 ----

    [Fact]
    public void 一覧に出るノードは_すべて決めた分類のどれかに入り_分類ごとにまとまって並ぶ()
    {
        var palette = NodeRegistry.Types.Where(t => t.InPalette).ToList();

        // 分類の付け忘れ (「ユーティリティ」のまま、など) を見つける
        Assert.All(palette, t => Assert.Contains(t.Category, NodeRegistry.Categories.All));
        // 並びが、決めた分類の順になっている (「すべて」の表示が、そのまま分類ごとのまとまりになる)
        var order = palette.Select(t => NodeRegistry.Categories.All.ToList().IndexOf(t.Category)).ToList();
        Assert.Equal(order.Order(), order);
        // 使われていない分類がない
        Assert.Equal(NodeRegistry.Categories.All, NodeFilter.Categories(palette));
    }

    // ---- 別名 (英字・ひらがなでも探せる) ----

    [Fact]
    public void 一覧に出るノードは_すべて別名を持ち_英字でも探せる()
    {
        var palette = NodeRegistry.Types.Where(t => t.InPalette).ToList();
        var meta = Meta();

        // 別名の付け忘れを見つける
        Assert.All(palette, t => Assert.False(string.IsNullOrWhiteSpace(t.Aliases), $"別名がありません: {t.DisplayName}"));

        IReadOnlyList<string> Names(string text) => [.. NodeFilter.Apply(palette, null, LibraryView.All, meta, text).Select(t => t.DisplayName)];
        Assert.Contains("ゲイン", Names("gain"));
        Assert.Contains("ゲイン", Names("げいん"));
        Assert.Contains("MIDI アルペジエーター", Names("arp"));
        Assert.Contains("画面の鍵盤", Names("piano"));
        Assert.Contains("アナライザー", Names("spectrum"));
        Assert.Contains("MIDI トランスポーズ", Names("transpose"));
        // 言葉をすべて含むものだけ
        Assert.Equal(["MIDI トランスポーズ"], Names("midi transpose"));
        Assert.Empty(Names("gain arp"));
        // 分類の名前でも探せる
        Assert.Contains("ミキサー", Names("音の加工"));
    }

    [Fact]
    public void 検索の欄にも_別名が効く()
    {
        var items = QuickAddSearch.BuildItems(NodeRegistry.Types.Where(t => t.InPalette), [], new PluginMetaStore(Path.Combine(_folder, "p.json")), Meta());
        Assert.Equal("ゲイン", QuickAddSearch.Search(items, "gain")[0].Title);
        Assert.Equal("MIDI アルペジエーター", QuickAddSearch.Search(items, "arp")[0].Title);
    }

    [Fact]
    public void 同じ名前の64bitと32bitのプラグインは_候補の詳細で見分けられる()
    {
        PluginInfo[] plugins =
        [
            new("C:\\a\\Gain64.dll", "0", "Gain", "", "", PluginKind.Effect, 64, "VST2"),
            new("C:\\a\\Gain32.dll", "0", "Gain", "", "", PluginKind.Effect, 32, "VST2"),
        ];
        var items = QuickAddSearch.BuildItems([], plugins, new PluginMetaStore(Path.Combine(_folder, "p.json")));

        Assert.Contains("64bit", items[0].Detail);
        Assert.Contains("32bit", items[1].Detail);
        Assert.NotEqual(items[0].Detail, items[1].Detail);
    }

    // ---- ポートからドラッグして足す (つなげるノードだけを出す) ----

    [Fact]
    public void ポートからドラッグすると_同じ種類で向きが反対のポートを持つノードだけが候補になる()
    {
        using var session = new Tumiki.Audio.Session.GraphSession();
        var items = QuickAddSearch.BuildItems(NodeRegistry.Types.Where(t => t.InPalette), [], new PluginMetaStore(Path.Combine(_folder, "p.json")), Meta());
        Tumiki.Core.Graph.PortInfo midiOut = Tumiki.Core.Graph.PortInfo.MidiOut("out", "MIDI");
        Tumiki.Core.Graph.PortInfo audioOut = Tumiki.Core.Graph.PortInfo.AudioOut("out1", "L");
        Tumiki.Core.Graph.PortInfo audioIn = Tumiki.Core.Graph.PortInfo.AudioIn("in1", "L");

        IReadOnlyList<string> Titles(Tumiki.Core.Graph.PortInfo source) =>
            [.. QuickConnect.Filter(items, source, session.PreviewPorts, PluginNodes.DefaultPortsFor).Select(i => i.Title)];

        // MIDI の出力から: MIDI の入力を持つもの (MIDI 出力、トランスポーズなど)。ゲインは含まない
        var fromMidi = Titles(midiOut);
        Assert.Contains("MIDI トランスポーズ", fromMidi);
        Assert.Contains("MIDI 出力", fromMidi);
        Assert.DoesNotContain("ゲイン", fromMidi);
        Assert.DoesNotContain("MIDI 入力", fromMidi);

        // オーディオの出力から: オーディオの入力を持つもの
        var fromAudio = Titles(audioOut);
        Assert.Contains("ゲイン", fromAudio);
        Assert.DoesNotContain("MIDI トランスポーズ", fromAudio);

        // オーディオの入力から: オーディオの出力を持つもの (テスト信号など)
        var toAudio = Titles(audioIn);
        Assert.Contains("テスト信号", toAudio);
        Assert.DoesNotContain("オーディオ出力", toAudio);
    }

    [Fact]
    public void プラグインは_足したときの標準のポートで_つなげるかを見分ける()
    {
        var instrument = new PluginInfo(@"C:\VST\synth.vst3", "a", "Synth", "Acme", "", PluginKind.Instrument, 64);
        var effect = new PluginInfo(@"C:\VST\fx.vst3", "b", "Fx", "Acme", "", PluginKind.Effect, 64);
        var midiOut = Tumiki.Core.Graph.PortInfo.MidiOut("out", "MIDI");

        Assert.NotNull(QuickConnect.FindTarget(PluginNodes.DefaultPortsFor(instrument), midiOut)); // 音源は MIDI の入力がある
        Assert.Null(QuickConnect.FindTarget(PluginNodes.DefaultPortsFor(effect), midiOut));
    }

    [Fact]
    public void つなぐ向きは_いつも出力から入力_ドラッグの元が入力なら_新しいノードが出力側()
    {
        Guid a = Guid.NewGuid(), b = Guid.NewGuid();
        var output = Tumiki.Core.Graph.PortInfo.AudioOut("out1", "L");
        var input = Tumiki.Core.Graph.PortInfo.AudioIn("in1", "L");

        var fromOutput = QuickConnect.Connection(a, output, b, input);
        Assert.Equal((a, "out1", b, "in1"), (fromOutput.SourceNodeId, fromOutput.SourcePortId, fromOutput.TargetNodeId, fromOutput.TargetPortId));

        var fromInput = QuickConnect.Connection(a, input, b, output);
        Assert.Equal((b, "out1", a, "in1"), (fromInput.SourceNodeId, fromInput.SourcePortId, fromInput.TargetNodeId, fromInput.TargetPortId));
    }

    // ---- お気に入り・最近使った順 ----

    [Fact]
    public void お気に入りと最近使った順は_保存して読み戻せる()
    {
        var meta = Meta();
        meta.SetFavorite("util.a", true);
        meta.MarkUsed("util.a");
        meta.MarkUsed("util.b");

        var loaded = Meta();

        Assert.True(loaded.IsFavorite("util.a"));
        Assert.False(loaded.IsFavorite("util.b"));
        Assert.Equal(0, loaded.RecentRank("util.b")); // いちばん新しい
        Assert.Equal(1, loaded.RecentRank("util.a"));
        Assert.Equal(-1, loaded.RecentRank("util.c"));
    }

    [Fact]
    public void お気に入りを外せる_最近使った順は上限で古いものから消え_同じものは先頭に戻る()
    {
        var meta = Meta();
        meta.SetFavorite("a", true);
        meta.SetFavorite("a", false);
        Assert.False(meta.IsFavorite("a"));

        for (int i = 0; i < NodeMetaStore.RecentCapacity + 3; i++) meta.MarkUsed("n" + i);
        Assert.Equal(-1, meta.RecentRank("n0"));
        Assert.Equal(0, meta.RecentRank("n" + (NodeMetaStore.RecentCapacity + 2)));

        meta.MarkUsed("n5");
        Assert.Equal(0, meta.RecentRank("n5"));
        Assert.Equal(1, meta.RecentRank("n" + (NodeMetaStore.RecentCapacity + 2)));
    }

    [Fact]
    public void 壊れたファイルでも_空から始めて_書き直せる()
    {
        var path = Path.Combine(_folder, "nodemeta.json");
        File.WriteAllText(path, "{ not json");
        var meta = new NodeMetaStore(path);
        Assert.False(meta.IsFavorite("a"));

        meta.SetFavorite("a", true);

        Assert.True(new NodeMetaStore(path).IsFavorite("a"));
        Assert.Empty(Directory.GetFiles(_folder, "*.tmp"));
    }

    // ---- 絞り込み ----

    [Fact]
    public void 分類と表示で絞り込む_最近使った表示は新しい順()
    {
        var meta = Meta();
        var types = new[] { Node("a1"), Node("a2"), Node("b1", "分類 B"), Node("b2", "分類 B") };
        meta.SetFavorite("a2", true);
        meta.SetFavorite("b2", true);
        meta.MarkUsed("b1");
        meta.MarkUsed("a1");

        IReadOnlyList<string> Ids(string? category, LibraryView view) => [.. NodeFilter.Apply(types, category, view, meta).Select(t => t.TypeId)];

        Assert.Equal(["a1", "a2", "b1", "b2"], Ids(null, LibraryView.All));
        Assert.Equal(["b1", "b2"], Ids("分類 B", LibraryView.All));
        Assert.Equal(["a2", "b2"], Ids(null, LibraryView.Favorites));
        Assert.Equal(["b2"], Ids("分類 B", LibraryView.Favorites));
        Assert.Equal(["a1", "b1"], Ids(null, LibraryView.Recent)); // 新しい順 (a1 → b1)
        Assert.Equal(["b1"], Ids("分類 B", LibraryView.Recent));
    }

    [Fact]
    public void 分類の一覧は_出てくる順で_重複しない()
    {
        var types = new[] { Node("a1"), Node("b1", "分類 B"), Node("a2"), Node("c1", "分類 C"), Node("b2", "分類 B") };
        Assert.Equal(["分類 A", "分類 B", "分類 C"], NodeFilter.Categories(types));
    }

    // ---- Ctrl+K の検索 ----

    [Fact]
    public void 検索の候補は_ノードのお気に入りと最近使った順が_同じ近さの中で効く()
    {
        var pluginMeta = new PluginMetaStore(Path.Combine(_folder, "pluginmeta.json"));
        var nodeMeta = Meta();
        var plain = Node("plain");
        var favorite = Node("favorite");
        var recent = Node("recent");
        nodeMeta.SetFavorite("favorite", true);
        nodeMeta.MarkUsed("recent");
        var plugin = new PluginInfo(@"C:\VST\x.vst3", "id", "名前 x", "Acme", "", PluginKind.Effect, 64);

        var items = QuickAddSearch.BuildItems([plain, recent, favorite], [plugin], pluginMeta, nodeMeta);

        // 言葉がないときは、ノード (お気に入り → 最近使った → ほか) → プラグイン
        Assert.Equal(["名前 favorite", "名前 recent", "名前 plain", "名前 x"], QuickAddSearch.Search(items, "").Select(i => i.Title));
        Assert.Equal("★ ノード", items.Single(i => i.Title == "名前 favorite").KindLabel);
        Assert.Equal("ノード", items.Single(i => i.Title == "名前 plain").KindLabel);

        // ノードのメタ情報を渡さなければ、ノードには付かない (今までどおり)
        var without = QuickAddSearch.BuildItems([plain, recent, favorite], [], pluginMeta);
        Assert.All(without, i => Assert.False(i.IsFavorite));
    }
}
