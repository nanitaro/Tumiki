// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using Tumiki.Audio.Nodes;
using Tumiki.Core.Plugins;
using Tumiki.Plugins;

namespace Tumiki.Tests;

/// <summary>プラグイン一覧の改善 (お気に入り、タグ、最近使った順、絞り込み)、検索して追加する欄、ユーザープリセット。</summary>
public sealed class PluginLibraryTests : IDisposable
{
    readonly string _folder;

    public PluginLibraryTests()
    {
        _folder = Path.Combine(AppContext.BaseDirectory, "PluginLibraryTests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_folder);
    }

    public void Dispose()
    {
        if (Directory.Exists(_folder) && Path.GetFullPath(_folder).StartsWith(AppContext.BaseDirectory, StringComparison.OrdinalIgnoreCase))
            Directory.Delete(_folder, recursive: true);
    }

    static PluginInfo Plugin(string name, string vendor = "Acme", PluginKind kind = PluginKind.Effect, string format = "VST3") =>
        new($@"C:\VST\{name}.vst3", "id-" + name, name, vendor, "", kind, 64, format);

    PluginMetaStore Meta() => new(Path.Combine(_folder, "meta.json"));

    // ---- お気に入り・タグ・最近使った順 ----

    [Fact]
    public void お気に入りとタグと最近使った順は_保存して読み戻せる()
    {
        var a = Plugin("Alpha");
        var b = Plugin("Beta");
        var meta = Meta();
        meta.SetFavorite(a, true);
        meta.SetTags(a, ["リバーブ", "space"]);
        meta.MarkUsed(a);
        meta.MarkUsed(b);

        var loaded = Meta();

        Assert.True(loaded.IsFavorite(a));
        Assert.False(loaded.IsFavorite(b));
        Assert.Equal(["リバーブ", "space"], loaded.TagsOf(a));
        Assert.Equal(0, loaded.RecentRank(b)); // いちばん新しい
        Assert.Equal(1, loaded.RecentRank(a));
        Assert.Equal(-1, loaded.RecentRank(Plugin("Gamma")));
    }

    [Fact]
    public void お気に入りを外せる_タグを空にすると消える_最近使った順は上限で古いものから消える()
    {
        var a = Plugin("Alpha");
        var meta = Meta();
        meta.SetFavorite(a, true);
        meta.SetFavorite(a, false);
        meta.SetTags(a, ["x"]);
        meta.SetTags(a, []);
        Assert.False(meta.IsFavorite(a));
        Assert.Empty(meta.TagsOf(a));
        Assert.Empty(meta.AllTags());

        for (int i = 0; i < PluginMetaStore.RecentCapacity + 5; i++) meta.MarkUsed(Plugin("P" + i));
        Assert.Equal(-1, meta.RecentRank(Plugin("P0")));
        Assert.Equal(0, meta.RecentRank(Plugin("P" + (PluginMetaStore.RecentCapacity + 4))));
    }

    [Fact]
    public void タグは_カンマで区切り_空や重複を除き_長さと数を制限する()
    {
        Assert.Equal(["EQ", "コンプ", "Tape"], PluginMetaStore.ParseTags(" EQ ,コンプ、 eq ,, Tape，"));
        var many = PluginMetaStore.ParseTags(string.Join(",", Enumerable.Range(1, 20).Select(i => "t" + i)));
        Assert.Equal(10, many.Count);
        Assert.Equal(24, PluginMetaStore.ParseTags(new string('a', 50))[0].Length);
    }

    [Fact]
    public void 壊れたファイルでも_空から始める()
    {
        var path = Path.Combine(_folder, "meta.json");
        File.WriteAllText(path, "{ not json");
        var meta = new PluginMetaStore(path);
        Assert.False(meta.IsFavorite(Plugin("Alpha")));
        meta.SetFavorite(Plugin("Alpha"), true); // 書き直せる
        Assert.True(new PluginMetaStore(path).IsFavorite(Plugin("Alpha")));
    }

    // ---- 絞り込み ----

    [Fact]
    public void 絞り込みは_種類_形式_開発元_タグ_お気に入り_最近使った順に対応する()
    {
        var meta = Meta();
        var eq = Plugin("Pro EQ", "Fab");
        var verb = Plugin("Big Verb", "Acme", format: "VST2");
        var synth = Plugin("Synth One", "Acme", PluginKind.Instrument);
        var all = new[] { eq, verb, synth };
        meta.SetFavorite(verb, true);
        meta.SetTags(eq, ["mix"]);
        meta.MarkUsed(synth);
        meta.MarkUsed(eq);

        IReadOnlyList<string> Names(PluginFilterCriteria c) => [.. PluginFilter.Apply(all, c, meta).Select(p => p.Name)];

        Assert.Equal(["Pro EQ", "Big Verb", "Synth One"], Names(new()));
        Assert.Equal(["Synth One"], Names(new(Kind: PluginKind.Instrument)));
        Assert.Equal(["Big Verb"], Names(new(Format: "VST2")));
        Assert.Equal(["Big Verb", "Synth One"], Names(new(Vendor: "acme")));
        Assert.Equal(["Pro EQ"], Names(new(Tag: "MIX")));
        Assert.Equal(["Big Verb"], Names(new(View: LibraryView.Favorites)));
        Assert.Equal(["Pro EQ", "Synth One"], Names(new(View: LibraryView.Recent))); // 新しい順
    }

    [Fact]
    public void 検索の文字は_空白で区切った言葉がすべて_名前か開発元かタグに含まれるものに絞る()
    {
        var meta = Meta();
        var p = Plugin("Big Verb", "Acme Audio");
        meta.SetTags(p, ["plate"]);
        var all = new[] { p, Plugin("Other", "Acme Audio") };

        Assert.Single(PluginFilter.Apply(all, new(Text: "big acme"), meta));
        Assert.Single(PluginFilter.Apply(all, new(Text: "PLATE verb"), meta));
        Assert.Empty(PluginFilter.Apply(all, new(Text: "big missing"), meta));
        Assert.Equal(2, PluginFilter.Apply(all, new(Text: "  "), meta).Count);
    }

    [Fact]
    public void 開発元の一覧は_空を除き_重複なく並べる()
    {
        var all = new[] { Plugin("a", "Zed"), Plugin("b", "acme"), Plugin("c", "ACME"), Plugin("d", " ") };
        Assert.Equal(["acme", "Zed"], PluginFilter.Vendors(all));
    }

    // ---- 検索して追加する欄 ----

    static NodeTypeInfo Node(string name, string category = "ユーティリティ") => new("t." + name, name, category, _ => throw new NotSupportedException());

    [Fact]
    public void 検索は_名前で始まるもの_含むもの_詳細に含むものの順で_ノードを先にする()
    {
        var meta = Meta();
        var items = QuickAddSearch.BuildItems(
            [Node("ゲイン"), Node("MIDI ゲート", "MIDI の道具"), Node("ミキサー")],
            [Plugin("Gate Pro"), Plugin("Magic Gain", "Gater Inc")], meta);

        var result = QuickAddSearch.Search(items, "gat");

        // 名前の先頭が gat: 「Gate Pro」。名前に含む: 「MIDI ゲート」は日本語なので含まない。詳細に含む: 「Magic Gain (Gater Inc)」
        Assert.Equal(["Gate Pro", "Magic Gain"], result.Select(i => i.Title));
        Assert.Equal(["ゲイン", "MIDI ゲート", "ミキサー", "Gate Pro", "Magic Gain"], QuickAddSearch.Search(items, "").Select(i => i.Title));
    }

    [Fact]
    public void 検索は_カテゴリやタグでも見つかり_お気に入りと最近使った順を先にする()
    {
        var meta = Meta();
        var plain = Plugin("Plain Verb");
        var fav = Plugin("Fav Verb");
        var recent = Plugin("Recent Verb");
        meta.SetFavorite(fav, true);
        meta.MarkUsed(recent);
        meta.SetTags(plain, ["shimmer"]);
        var items = QuickAddSearch.BuildItems([Node("アルペジエーター", "MIDI の道具")], [plain, fav, recent], meta);

        Assert.Equal(["アルペジエーター"], QuickAddSearch.Search(items, "midi の道具").Select(i => i.Title));
        Assert.Equal(["Plain Verb"], QuickAddSearch.Search(items, "shimmer").Select(i => i.Title));
        Assert.Equal(["Fav Verb", "Recent Verb", "Plain Verb"], QuickAddSearch.Search(items, "verb").Select(i => i.Title));
    }

    [Fact]
    public void 検索の候補は_上限で打ち切る()
    {
        var plugins = Enumerable.Range(0, 500).Select(i => Plugin("Plug" + i));
        var items = QuickAddSearch.BuildItems([], plugins, Meta());
        Assert.Equal(QuickAddSearch.MaxResults, QuickAddSearch.Search(items, "plug").Count);
    }

    // ---- ユーザープリセット ----

    PresetSource Source(string name = "My Synth", string file = @"C:\VST\mysynth.vst3", List<string>? loaded = null, bool failSave = false) =>
        new("VST3", file, name, ".vstpreset",
            path =>
            {
                File.WriteAllText(path, "state of " + name);
                if (failSave) throw new IOException("保存できません");
            },
            path => loaded?.Add(File.ReadAllText(path)));

    UserPresetStore Presets() => new(Path.Combine(_folder, "presets"));

    [Fact]
    public void プリセットは_名前を付けて保存し_一覧に出て_読み込める()
    {
        var store = Presets();
        var loaded = new List<string>();
        var source = Source(loaded: loaded);

        store.Save(source, "Warm Pad");
        store.Save(source, "Bass");

        Assert.Equal(["Bass", "Warm Pad"], store.List(source));
        store.Load(source, "Warm Pad");
        Assert.Equal(["state of My Synth"], loaded);
        Assert.EndsWith("Bass.vstpreset", store.PathFor(source, "Bass"));
    }

    [Fact]
    public void プリセットは_同じ名前で上書きでき_消せる_プラグインごとに別のフォルダになる()
    {
        var store = Presets();
        var a = Source("Synth", @"C:\VST\a.vst3");
        var b = Source("Synth", @"C:\VST\b.vst3"); // 名前が同じで、ファイルが違う

        store.Save(a, "Lead");
        store.Save(a, "Lead"); // 上書き
        Assert.Equal(["Lead"], store.List(a));
        Assert.Empty(store.List(b));
        Assert.NotEqual(store.FolderFor(a), store.FolderFor(b));

        store.Delete(a, "Lead");
        Assert.Empty(store.List(a));
        store.Delete(a, "Lead"); // ないものを消しても、失敗しない
    }

    [Fact]
    public void プリセットの名前は_ファイル名に使えない文字を直し_空なら断る()
    {
        var store = Presets();
        var source = Source();

        store.Save(source, @"a/b:c*?");

        Assert.Equal(["a_b_c__"], store.List(source));
        Assert.Throws<ArgumentException>(() => store.Save(source, "  . "));
        Assert.Equal(64, UserPresetStore.SafeName(new string('x', 100)).Length);
    }

    [Fact]
    public void 保存に失敗しても_前のプリセットと一時ファイルを残さない()
    {
        var store = Presets();
        var good = Source();
        store.Save(good, "Keep");

        Assert.Throws<IOException>(() => store.Save(Source(failSave: true), "Keep"));

        Assert.Equal(["Keep"], store.List(good));
        Assert.Equal("state of My Synth", File.ReadAllText(store.PathFor(good, "Keep")));
        Assert.Empty(Directory.GetFiles(store.FolderFor(good), "*.tmp"));
    }

    [Fact]
    public void ないプリセットを読み込むと_見つからない例外になる()
    {
        Assert.Throws<FileNotFoundException>(() => Presets().Load(Source(), "none"));
    }
}
