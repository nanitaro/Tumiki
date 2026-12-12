// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Collections.Concurrent;
using Tumiki.Audio.Nodes;

namespace Tumiki.Tests;

public sealed class BackgroundFileLoaderTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task 再読み込み後は_古い結果もエラーも反映しない(bool fails)
    {
        using var loader = new BackgroundFileLoader();
        using var release = new ManualResetEventSlim();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var values = new ConcurrentQueue<string>();
        var errors = new ConcurrentQueue<Exception>();
        CancellationToken previous = default;
        var old = loader.Start<string>(() => { }, token =>
        {
            previous = token;
            started.SetResult();
            if (!release.Wait(TimeSpan.FromSeconds(10))) throw new TimeoutException();
            if (fails) throw new IOException("古い読み込みの失敗");
            return "old";
        }, values.Enqueue, errors.Enqueue);
        try
        {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            await loader.Start(() => { }, _ => "new", values.Enqueue, errors.Enqueue);
            Assert.True(previous.IsCancellationRequested);
        }
        finally { release.Set(); }
        await old.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        Assert.Equal(["new"], values.ToArray());
        Assert.Empty(errors);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task 破棄後は_結果もエラーも反映せず_次の読み込みも始めない(bool fails)
    {
        using var loader = new BackgroundFileLoader();
        using var release = new ManualResetEventSlim();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var values = new ConcurrentQueue<string>();
        var errors = new ConcurrentQueue<Exception>();
        var pending = loader.Start<string>(() => { }, _ =>
        {
            started.SetResult();
            if (!release.Wait(TimeSpan.FromSeconds(10))) throw new TimeoutException();
            if (fails) throw new IOException("破棄後の失敗");
            return "ignored";
        }, values.Enqueue, errors.Enqueue);
        try
        {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            loader.Dispose();
        }
        finally { release.Set(); }
        await pending.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        await loader.Start<string>(() => throw new InvalidOperationException("開始してはいけない"),
            _ => throw new InvalidOperationException("読んではいけない"), values.Enqueue, errors.Enqueue);
        Assert.Empty(values);
        Assert.Empty(errors);
    }

    [Fact]
    public async Task 今の読み込みの失敗を知らせ_次の読み込みでは回復できる()
    {
        using var loader = new BackgroundFileLoader();
        var error = new IOException("読めないファイル");
        var errors = new ConcurrentQueue<Exception>();
        var values = new ConcurrentQueue<string>();
        await loader.Start<string>(() => { }, _ => throw error, values.Enqueue, errors.Enqueue);
        Assert.Same(error, Assert.Single(errors));
        await loader.Start(() => { }, _ => "recovered", values.Enqueue, errors.Enqueue);
        Assert.Equal("recovered", Assert.Single(values));
    }
}
