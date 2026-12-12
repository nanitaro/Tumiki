// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using Tumiki.Plugins;
using Tumiki.Plugins.Control;

namespace Tumiki.Tests;

/// <summary>プラグインの画面での変更の見張り (パラメータの値の比べ合い)。</summary>
public sealed class PluginChangeWatcherTests
{
    static ParameterValue P(string key, double value) => new(key, key, value, value.ToString("F2"), 0);

    [Fact]
    public void 最初は基準にするだけで_値が同じなら変更なし_変わったら変更あり()
    {
        var watcher = new PluginChangeWatcher();
        var id = Guid.NewGuid();

        Assert.False(watcher.Check(id, [P("gain", 0.5), P("mix", 1)])); // 基準
        Assert.False(watcher.Check(id, [P("gain", 0.5), P("mix", 1)]));
        Assert.True(watcher.Check(id, [P("gain", 0.6), P("mix", 1)]));
        Assert.False(watcher.Check(id, [P("gain", 0.6), P("mix", 1)])); // 新しい値が基準になる
    }

    [Fact]
    public void 丸めのゆらぎ程度の違いは_変更とみなさない()
    {
        var watcher = new PluginChangeWatcher();
        var id = Guid.NewGuid();
        watcher.Check(id, [P("gain", 0.5)]);

        Assert.False(watcher.Check(id, [P("gain", 0.5 + 1e-8)]));
    }

    [Fact]
    public void ノードごとに基準を持つ()
    {
        var watcher = new PluginChangeWatcher();
        Guid a = Guid.NewGuid(), b = Guid.NewGuid();
        watcher.Check(a, [P("x", 0.1)]);
        watcher.Check(b, [P("x", 0.9)]);

        Assert.False(watcher.Check(a, [P("x", 0.1)]));
        Assert.False(watcher.Check(b, [P("x", 0.9)]));
        Assert.True(watcher.Check(a, [P("x", 0.2)]));
    }

    [Fact]
    public void 閉じたノードの基準は捨て_開き直した最初は基準にするだけ()
    {
        var watcher = new PluginChangeWatcher();
        var id = Guid.NewGuid();
        watcher.Check(id, [P("x", 0.1)]);

        watcher.Prune([]); // エディタが閉じた

        Assert.False(watcher.Check(id, [P("x", 0.7)])); // 閉じている間に変わっていても、開き直した最初は基準
        Assert.True(watcher.Check(id, [P("x", 0.8)]));
    }

    [Fact]
    public void 作り直したら_忘れて取り直す()
    {
        var watcher = new PluginChangeWatcher();
        var id = Guid.NewGuid();
        watcher.Check(id, [P("x", 0.1)]);

        watcher.Forget(id);

        Assert.False(watcher.Check(id, [P("x", 0.5)]));
    }
}
