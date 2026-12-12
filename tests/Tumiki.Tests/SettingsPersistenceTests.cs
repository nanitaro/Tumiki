// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Text.Json;
using Tumiki.Core.Plugins;
using Tumiki.Plugins;

namespace Tumiki.Tests;

public sealed class SettingsPersistenceTests : IDisposable
{
    readonly string _folder = Path.Combine(AppContext.BaseDirectory, "SettingsPersistenceTests-" + Guid.NewGuid().ToString("N"));

    public SettingsPersistenceTests() => Directory.CreateDirectory(_folder);

    [Fact]
    public void 既存の設定を読んで書き戻しても_JSONの構造とキーの比較方法を保つ()
    {
        var plugin = new PluginInfo(@"C:\VST\a.vst3", "id", "A", "Acme", "", PluginKind.Effect, 64);
        var key = PluginMetaStore.KeyOf(plugin);
        var metaPath = Path.Combine(_folder, "meta.json");
        File.WriteAllText(metaPath, JsonSerializer.Serialize(new { favorites = new[] { key.ToUpperInvariant() }, recent = new[] { key }, tags = new { } }));
        var meta = new PluginMetaStore(metaPath);
        Assert.True(meta.IsFavorite(plugin));
        meta.SetTags(plugin, ["音色"]);
        using var json = JsonDocument.Parse(File.ReadAllText(metaPath));
        Assert.Equal(3, json.RootElement.EnumerateObject().Count());
        Assert.True(json.RootElement.TryGetProperty("favorites", out _));
        Assert.True(json.RootElement.TryGetProperty("tags", out _));
        Assert.True(json.RootElement.TryGetProperty("recent", out _));

        File.WriteAllText(Path.Combine(_folder, "editorscale.json"), """{"VST3|A|B":"1.25"}""");
        var scales = new EditorScaleStore(_folder);
        Assert.Equal("1.25", scales.Get("vst3|a|b"));
        scales.Set("vst3|a|b", "system");
        Assert.Equal("system", new EditorScaleStore(_folder).Get("VST3|A|B"));
        Assert.Empty(Directory.GetFiles(_folder, "*.tmp"));
    }

    [Fact]
    public void メタデータの空の項目を補い_正常なファイルとして保存し直せる()
    {
        var path = Path.Combine(_folder, "nodes.json");
        File.WriteAllText(path, """{"favorites":null,"recent":null}""");
        var store = new NodeMetaStore(path);
        store.SetFavorite("util.gain", true);
        store.MarkUsed("util.gain");
        var loaded = new NodeMetaStore(path);
        Assert.True(loaded.IsFavorite("UTIL.GAIN"));
        Assert.Equal(0, loaded.RecentRank("UTIL.GAIN"));
        Assert.False(File.Exists(path + ".tmp"));
    }

    [Fact]
    public void 保存先に書けなくても_変更した設定はメモリに残る()
    {
        var blocked = Path.Combine(_folder, "file");
        File.WriteAllText(blocked, "directory にはできないファイル");
        var nodeStore = new NodeMetaStore(Path.Combine(blocked, "nodes.json"));
        nodeStore.SetFavorite("util.gain", true);
        Assert.True(nodeStore.IsFavorite("util.gain"));
        var scales = new EditorScaleStore(blocked);
        scales.Set("test", "system");
        Assert.Equal("system", scales.Get("test"));
        var programs = new ProgramStripStore(blocked);
        programs.Set("test", false);
        Assert.False(programs.Get("test"));
        Assert.Equal("directory にはできないファイル", File.ReadAllText(blocked));
    }

    public void Dispose()
    {
        if (Directory.Exists(_folder) && Path.GetFullPath(_folder).StartsWith(AppContext.BaseDirectory, StringComparison.OrdinalIgnoreCase))
            Directory.Delete(_folder, recursive: true);
    }
}
