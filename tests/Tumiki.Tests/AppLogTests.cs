// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using Tumiki.Core.Logging;

namespace Tumiki.Tests;

// AppLog は静的な状態を持つので、このクラスのテストは同時に動かさない
[Collection("AppLog")]
public class AppLogTests : IDisposable
{
    readonly string _root = Path.Combine(AppContext.BaseDirectory, "AppLogTests", Guid.NewGuid().ToString("N"));

    string LogDirectory => Path.Combine(_root, "logs");

    string SettingsPath => Path.Combine(_root, "logsettings.json");

    public void Dispose()
    {
        AppLog.Shutdown();
        try { Directory.Delete(_root, recursive: true); }
        catch (IOException) { }
        // 専用フォルダが空になったら、それも消す
        var parent = Path.GetDirectoryName(_root)!;
        if (Directory.Exists(parent) && !Directory.EnumerateFileSystemEntries(parent).Any()) Directory.Delete(parent);
    }

    string ReadAll()
    {
        if (!Directory.Exists(LogDirectory)) return "";
        return string.Join("\n", Directory.GetFiles(LogDirectory, "tumiki-*.log").Select(p => File.ReadAllText(p)));
    }

    [Fact]
    public void 一行の形は_時刻と水準と分類と本文で_改行は一行にまとめる()
    {
        var line = AppLog.Format(new DateTime(2026, 11, 27, 9, 8, 7, 123), LogLevel.Warning, "エンジン", "a\r\nb", new InvalidOperationException("boom"));

        Assert.StartsWith("2026-11-27 09:08:07.123 WARN  [エンジン] a | b | ", line);
        Assert.Contains("boom", line);
        Assert.DoesNotContain('\n', line);
    }

    [Fact]
    public void 既定ではオフで_ファイルもフォルダも作らない()
    {
        AppLog.Initialize(LogDirectory, SettingsPath);
        AppLog.Info("テスト", "書かれない");
        AppLog.Flush();

        Assert.False(AppLog.Enabled);
        Assert.False(Directory.Exists(LogDirectory));
    }

    [Fact]
    public void オンにすると書かれ_オフにすると書かれなくなる()
    {
        AppLog.Initialize(LogDirectory, SettingsPath);
        AppLog.SetEnabled(true);
        AppLog.Info("テスト", "一つ目の行");
        AppLog.Error("テスト", "二つ目の行", new InvalidOperationException("原因"));
        AppLog.SetEnabled(false);
        AppLog.Info("テスト", "オフのあとの行");

        var text = ReadAll();
        Assert.Contains("[テスト] 一つ目の行", text);
        Assert.Contains("ERROR [テスト] 二つ目の行", text);
        Assert.Contains("原因", text);
        Assert.DoesNotContain("オフのあとの行", text);
    }

    [Fact]
    public void オンかオフかは設定のファイルに覚えて_次の起動で戻る()
    {
        AppLog.Initialize(LogDirectory, SettingsPath);
        AppLog.SetEnabled(true);
        AppLog.Shutdown();                                   // アプリの終了 (設定は変えない)

        AppLog.Initialize(LogDirectory, SettingsPath);
        Assert.True(AppLog.Enabled);

        AppLog.SetEnabled(false);
        AppLog.Initialize(LogDirectory, SettingsPath);
        Assert.False(AppLog.Enabled);
    }

    [Fact]
    public void 壊れた設定のファイルは_オフとして扱う()
    {
        Directory.CreateDirectory(_root);
        File.WriteAllText(SettingsPath, "{ これは JSON ではない");

        AppLog.Initialize(LogDirectory, SettingsPath);

        Assert.False(AppLog.Enabled);
    }

    [Fact]
    public void Flushすると_積んだ行がすべてファイルに入る()
    {
        AppLog.Initialize(LogDirectory, SettingsPath);
        AppLog.SetEnabled(true);
        for (var i = 0; i < 200; i++) AppLog.Info("テスト", $"行 {i}");
        AppLog.Flush();

        var text = ReadAll();
        Assert.Contains("行 0", text);
        Assert.Contains("行 199", text);
        Assert.True(AppLog.Enabled);                         // 立て直したあとも、書き続ける
    }

    [Fact]
    public void 有効にするとき_古い日のファイルだけ消す()
    {
        Directory.CreateDirectory(LogDirectory);
        var old = Path.Combine(LogDirectory, "tumiki-20200101.log");
        var recent = Path.Combine(LogDirectory, "tumiki-20991231.log");
        File.WriteAllText(old, "古い");
        File.WriteAllText(recent, "新しい");
        File.SetLastWriteTime(old, DateTime.Now.AddDays(-30));

        AppLog.Initialize(LogDirectory, SettingsPath);
        AppLog.SetEnabled(true);
        AppLog.Shutdown();

        Assert.False(File.Exists(old));
        Assert.True(File.Exists(recent));
    }
}
