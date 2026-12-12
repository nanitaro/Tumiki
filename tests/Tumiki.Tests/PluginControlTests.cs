// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using Tumiki.Plugins.Control;

namespace Tumiki.Tests;

/// <summary>
/// オーディオスレッドの処理を止めて作業する仕組み。状態の書き出し (getState) は TryRunSuspended を通す
/// (S-MU2000 は、process の中で止まっている間に getState を呼ぶと、二度と戻らなかった)。
/// </summary>
public class PluginControlTests
{
    [Fact]
    public void 止めている間は処理に入れず_結果を返す()
    {
        var control = new PluginControl();
        var entered = true;
        var ok = control.TryRunSuspended(() =>
        {
            entered = control.TryEnterProcess();
            return 42;
        }, TimeSpan.FromSeconds(1), out var result);
        Assert.True(ok);
        Assert.False(entered);
        Assert.Equal(42, result);
        Assert.False(control.IsBusy);
        Assert.True(control.TryEnterProcess()); // 終わったら、また処理できる
        control.ExitProcess();
    }

    [Fact]
    public async Task 処理の途中なら_終わるのを待ってから実行する()
    {
        var control = new PluginControl();
        Assert.True(control.TryEnterProcess()); // オーディオスレッドが処理中
        var exitedAt = 0L;
        var token = TestContext.Current.CancellationToken;
        var audio = Task.Run(async () =>
        {
            await Task.Delay(100, token);
            Interlocked.Exchange(ref exitedAt, Environment.TickCount64);
            control.ExitProcess();
        }, token);
        var ok = control.TryRunSuspended(() => Environment.TickCount64, TimeSpan.FromSeconds(5), out var ranAt);
        await audio;
        Assert.True(ok);
        Assert.True(Interlocked.Read(ref exitedAt) > 0);
        Assert.True(ranAt >= Interlocked.Read(ref exitedAt));
    }

    [Fact]
    public void 処理が終わらなければ_呼ばずに諦める()
    {
        var control = new PluginControl();
        Assert.True(control.TryEnterProcess()); // process の中で止まったまま
        var called = false;
        var ok = control.TryRunSuspended(() => called = true, TimeSpan.FromMilliseconds(50), out _);
        Assert.False(ok);
        Assert.False(called);
        Assert.False(control.IsBusy); // 止めた印は戻す
        control.ExitProcess();
    }

    [Fact]
    public void 失敗は例外のまま返し_止めた印を戻す()
    {
        var control = new PluginControl();
        Assert.Throws<InvalidOperationException>(() => control.TryRunSuspended<int>(() => throw new InvalidOperationException(), TimeSpan.FromSeconds(1), out _));
        Assert.False(control.IsBusy);
    }
}
