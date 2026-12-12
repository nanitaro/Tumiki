// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using Tumiki.Core.Project;

namespace Tumiki.Tests;

public sealed class RecentFilesTests : IDisposable
{
    readonly string _folder;

    public RecentFilesTests()
    {
        _folder = Path.Combine(AppContext.BaseDirectory, "RecentFilesTests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_folder);
    }

    public void Dispose()
    {
        if (Directory.Exists(_folder) && Path.GetFullPath(_folder).StartsWith(AppContext.BaseDirectory, StringComparison.OrdinalIgnoreCase))
            Directory.Delete(_folder, recursive: true);
    }

    [Fact]
    public void 新しいものが先頭に来て_同じファイルは1つにまとまる()
    {
        var recent = new RecentFiles();
        recent.Add(@"C:\a\one.tumiki");
        recent.Add(@"C:\a\two.tumiki");
        recent.Add(@"C:\A\ONE.tumiki"); // 大文字と小文字が違うだけの同じファイル

        Assert.Equal([@"C:\A\ONE.tumiki", @"C:\a\two.tumiki"], recent.Files);
    }

    [Fact]
    public void 上限を超えると古いものから消える()
    {
        var recent = new RecentFiles();
        for (int i = 0; i < RecentFiles.Capacity + 3; i++) recent.Add($@"C:\p\{i}.tumiki");

        Assert.Equal(RecentFiles.Capacity, recent.Files.Count);
        Assert.Equal($@"C:\p\{RecentFiles.Capacity + 2}.tumiki", recent.Files[0]);
        Assert.DoesNotContain(@"C:\p\0.tumiki", recent.Files);
    }

    [Fact]
    public void 保存して読み戻せる_設定も残る()
    {
        var path = Path.Combine(_folder, "sub", "recent.json");
        var recent = new RecentFiles { OpenLastOnStartup = true };
        recent.Add(@"C:\x\song.tumiki");
        recent.Save(path);

        var loaded = RecentFiles.Load(path);

        Assert.True(loaded.OpenLastOnStartup);
        Assert.Equal([@"C:\x\song.tumiki"], loaded.Files);
    }

    [Fact]
    public void ないファイルや壊れたファイルは_空の一覧になる()
    {
        Assert.Empty(RecentFiles.Load(Path.Combine(_folder, "none.json")).Files);

        var broken = Path.Combine(_folder, "broken.json");
        File.WriteAllText(broken, "{ not json");
        Assert.Empty(RecentFiles.Load(broken).Files);
    }

    [Fact]
    public void 消せる()
    {
        var recent = new RecentFiles();
        recent.Add(@"C:\a\one.tumiki");
        recent.Remove(@"c:\a\ONE.tumiki");
        Assert.Empty(recent.Files);
    }
}
