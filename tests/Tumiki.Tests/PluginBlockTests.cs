// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Text.Json.Nodes;
using Tumiki.Plugins;

namespace Tumiki.Tests;

/// <summary>読み込み中に落ちたプラグインの記録と、次回から読み込まない動き。プラグインの読み込みの入口 (静的) を差し替えるので、実プラグインのテストと同時に動かさない。</summary>
[Collection("Plugins")]
public sealed class PluginBlockTests : IDisposable
{
    readonly string _folder;
    readonly PluginBlockStore _savedBlocks = PluginNodes.Blocks;
    readonly PluginLoadGuard _savedGuard = PluginNodes.Guard;

    public PluginBlockTests()
    {
        _folder = Path.Combine(AppContext.BaseDirectory, "PluginBlockTests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_folder);
    }

    public void Dispose()
    {
        PluginNodes.Blocks = _savedBlocks;
        PluginNodes.Guard = _savedGuard;
        if (Directory.Exists(_folder) && Path.GetFullPath(_folder).StartsWith(AppContext.BaseDirectory, StringComparison.OrdinalIgnoreCase))
            Directory.Delete(_folder, recursive: true);
    }

    string BlockFile => Path.Combine(_folder, "pluginblock.json");

    // ---- 記録 ----

    [Fact]
    public void 記録は_追加と解除ができ_保存して読み戻せる()
    {
        var store = new PluginBlockStore(BlockFile);
        store.Block("VST3|C:\\a.vst3|id1", "A");
        store.Block("VST3|C:\\a.vst3|id1", "A"); // 二重に足さない
        store.Block("VST2|C:\\b.dll|", "B");

        var reloaded = new PluginBlockStore(BlockFile);
        Assert.Equal(["A", "B"], reloaded.All.Select(b => b.Name));
        Assert.True(reloaded.IsBlocked("VST3|C:\\a.vst3|id1"));
        Assert.True(reloaded.IsBlocked("vst3|c:\\A.VST3|ID1")); // 大文字小文字は区別しない

        Assert.True(reloaded.Unblock("VST3|C:\\a.vst3|id1"));
        Assert.False(reloaded.Unblock("VST3|C:\\a.vst3|id1"));
        Assert.Equal(["B"], new PluginBlockStore(BlockFile).All.Select(b => b.Name));
        Assert.Empty(Directory.GetFiles(_folder, "*.tmp"));
    }

    [Fact]
    public void 壊れた記録でも_空から始めて_書き直せる()
    {
        File.WriteAllText(BlockFile, "{ not json");
        var store = new PluginBlockStore(BlockFile);
        Assert.Empty(store.All);

        store.Block("k", "n");

        Assert.True(new PluginBlockStore(BlockFile).IsBlocked("k"));
    }

    // ---- 読み込み中の印 ----

    [Fact]
    public void 読み込み中は印が残り_終われば消える_例外で終わっても消える()
    {
        var guard = new PluginLoadGuard(_folder, pid: 100);
        var file = Path.Combine(_folder, "loading", "loading-100.json");

        using (guard.Begin("VST3|x|1", "X"))
        {
            Assert.True(File.Exists(file));
        }
        Assert.False(File.Exists(file));

        try
        {
            using (guard.Begin("VST3|y|2", "Y"))
            {
                Assert.True(File.Exists(file));
                throw new InvalidOperationException("読み込みに失敗");
            }
        }
        catch (InvalidOperationException)
        {
        }
        Assert.False(File.Exists(file));
    }

    [Fact]
    public void 動いていないプロセスの印は回収して記録に入れ_動いているプロセスと自分の印は触らない()
    {
        var running = new HashSet<int> { 300 };
        var blocks = new PluginBlockStore(BlockFile);

        // 別のプロセス (200: 落ちた、300: まだ動いている) の印を、あらかじめ置く
        new PluginLoadGuard(_folder, pid: 200, isRunning: running.Contains).Begin("VST3|crashed|1", "落ちたプラグイン");
        new PluginLoadGuard(_folder, pid: 300, isRunning: running.Contains).Begin("VST3|alive|2", "動いているほう");
        var me = new PluginLoadGuard(_folder, pid: 400, isRunning: running.Contains);
        me.Begin("VST3|mine|3", "自分の読み込み中");

        var recovered = me.RecoverCrashed(blocks);

        Assert.Equal(["落ちたプラグイン"], recovered.Select(b => b.Name));
        Assert.True(blocks.IsBlocked("VST3|crashed|1"));
        Assert.False(blocks.IsBlocked("VST3|alive|2"));
        Assert.False(blocks.IsBlocked("VST3|mine|3"));
        Assert.False(File.Exists(Path.Combine(_folder, "loading", "loading-200.json"))); // 回収したので消える
        Assert.True(File.Exists(Path.Combine(_folder, "loading", "loading-300.json")));
        Assert.True(File.Exists(Path.Combine(_folder, "loading", "loading-400.json")));
    }

    [Fact]
    public void 壊れた印は_消すだけで_記録には入れない()
    {
        Directory.CreateDirectory(Path.Combine(_folder, "loading"));
        File.WriteAllText(Path.Combine(_folder, "loading", "loading-500.json"), "{ not json");
        var blocks = new PluginBlockStore(BlockFile);

        var recovered = new PluginLoadGuard(_folder, pid: 1, isRunning: _ => false).RecoverCrashed(blocks);

        Assert.Empty(recovered);
        Assert.Empty(blocks.All);
        Assert.False(File.Exists(Path.Combine(_folder, "loading", "loading-500.json")));
    }

    // ---- 読み込まない動き ----

    [Fact]
    public void ブロック中のプラグインは_読み込まず_ポートを持つノードになり_解除すると読み込みに進む()
    {
        PluginNodes.Blocks = new PluginBlockStore(BlockFile);
        PluginNodes.Guard = new PluginLoadGuard(_folder, pid: 1);
        var settings = new JsonObject { ["path"] = Path.Combine(_folder, "ない.vst3"), ["classId"] = "c1", ["name"] = "ないプラグイン", ["instrument"] = true, ["midiIn"] = true };
        var key = PluginNodes.KeyOf("VST3", settings);
        PluginNodes.Blocks.Block(key, "ないプラグイン");

        using var node = PluginNodes.Create("VST3", settings);

        var blocked = Assert.IsType<BlockedPluginNode>(node);
        Assert.Equal(key, blocked.Key);
        Assert.NotEmpty(blocked.Ports); // つなぎ先が残る
        Assert.False(File.Exists(Path.Combine(_folder, "loading", "loading-1.json"))); // 読み込もうとしていない

        // 解除すると、読み込もうとする (ファイルがないので、読み込めなかった状態のノードになる。落ちない)
        PluginNodes.Blocks.Unblock(key);
        using var reloaded = PluginNodes.Create("VST3", settings);
        Assert.IsNotType<BlockedPluginNode>(reloaded);
        Assert.False(File.Exists(Path.Combine(_folder, "loading", "loading-1.json"))); // 終わったので、印は消えている
    }
}
