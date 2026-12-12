// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using Tumiki.Plugins;

namespace Tumiki.Tests;

public class EditorSizeFollowerTests
{
    static EditorSizeFollower Started((int, int) size)
    {
        var follower = new EditorSizeFollower();
        follower.Start(size);
        return follower;
    }

    [Fact]
    public void プラグインの知らせには窓を合わせる()
    {
        var follower = Started((400, 300));
        Assert.True(follower.OnPluginSize(800, 600, 0));
        Assert.False(follower.UserSized);
    }

    [Fact]
    public void 大きさを変えられないエディタは利用者の状態にならない()
    {
        var follower = Started((400, 300));
        Assert.False(follower.BeginUserSizing(canResize: false));
        Assert.False(follower.UserSized);
        Assert.False(follower.ShouldSendToPlugin(500, 400, 0));
    }

    [Fact]
    public void 利用者の大きさは変わったときだけプラグインへ伝える()
    {
        var follower = Started((400, 300));
        Assert.False(follower.ShouldSendToPlugin(500, 400, 0)); // 合わせている間は伝えない (プラグインから来た変化)
        Assert.True(follower.BeginUserSizing(canResize: true));
        Assert.False(follower.BeginUserSizing(canResize: true));
        Assert.False(follower.ShouldSendToPlugin(400, 300, 0)); // 今の大きさと同じ
        Assert.True(follower.ShouldSendToPlugin(1200, 900, 0));
        Assert.False(follower.ShouldSendToPlugin(1200, 900, 10));
    }

    [Fact]
    public void 伝えた大きさの返事では利用者の状態を解かない()
    {
        var follower = Started((400, 300));
        follower.BeginUserSizing(canResize: true);
        Assert.True(follower.ShouldSendToPlugin(1200, 900, 1000));
        Assert.False(follower.OnPluginSize(1200, 900, 5000));   // 同じ大きさ
        Assert.False(follower.OnPluginSize(1196, 900, 1100));  // 丸めて返してきた
        Assert.True(follower.UserSized);
    }

    [Fact]
    public void ドラッグ中のプラグインの知らせは無視する()
    {
        var follower = Started((400, 300));
        follower.BeginUserSizing(canResize: true);
        follower.SetSizeMoving(true);
        Assert.False(follower.OnPluginSize(640, 480, 10_000));
        follower.SetSizeMoving(false);
        Assert.True(follower.OnPluginSize(640, 480, 10_000));
    }

    [Fact]
    public void 最大化のあとのズームではプラグインに合わせる状態に戻る()
    {
        // Surge XT: 最大化 → 解除 → ズーム。ズームの知らせで、窓をプラグインに合わせ直す
        var follower = Started((900, 600));
        follower.BeginUserSizing(canResize: true);
        Assert.True(follower.ShouldSendToPlugin(1900, 1000, 1000));
        Assert.True(follower.ShouldSendToPlugin(900, 600, 2000));
        Assert.True(follower.OnPluginSize(1125, 750, 5000));
        Assert.False(follower.UserSized);
    }
}
