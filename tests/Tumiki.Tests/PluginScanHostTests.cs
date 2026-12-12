// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Diagnostics;
using System.Text;
using Tumiki.Plugins.Scanning;
using Tumiki.Core.Plugins;

namespace Tumiki.Tests;

public class PluginScanHostTests
{
    static ProcessStartInfo Command(string command)
    {
        var info = new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "cmd.exe"))
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        info.ArgumentList.Add("/d");
        info.ArgumentList.Add("/c");
        info.ArgumentList.Add(command);
        return info;
    }

    /// <summary>スクリプトを PowerShell で動かす (cmd の echo では、JSON の引用符をそのまま出せないため)。</summary>
    static ProcessStartInfo PowerShell(string script)
    {
        var info = Command("");
        info.FileName = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "WindowsPowerShell", "v1.0", "powershell.exe");
        info.ArgumentList.Clear();
        info.ArgumentList.Add("-NoProfile");
        info.ArgumentList.Add("-EncodedCommand");
        info.ArgumentList.Add(Convert.ToBase64String(Encoding.Unicode.GetBytes(script)));
        return info;
    }

    [Fact]
    public async Task 正常終了したプロセスのJSONを読み取る()
    {
        var host = new PluginScanHost("");
        var info = PowerShell("""
            [Console]::Out.WriteLine('[{"ClassId":"test","Name":"Probe","Vendor":"Vendor","SubCategories":"","Kind":0}]')
            """);
        var (classes, error) = await host.RunProcessAsync(info, TestContext.Current.CancellationToken);
        Assert.Null(error);
        var entry = Assert.Single(classes);
        Assert.Equal("test", entry.ClassId);
        Assert.Equal("Probe", entry.Name);
    }

    [Fact]
    public async Task プラグインが標準出力へ書いた文字があっても最終行のJSONを読み取る()
    {
        // Hyper Canvas は、読み込み中にプログラム名の一覧 ("00:   " … ) を標準出力へ書く
        var (classes, error) = await new PluginScanHost("").RunProcessAsync(PowerShell("""
            [Console]::Out.WriteLine('00:   ')
            [Console]::Out.WriteLine('06: High Q')
            [Console]::Out.Write("`n" + '[{"ClassId":"0","Name":"Probe","Vendor":"Vendor","SubCategories":"","Kind":1}]')
            """), TestContext.Current.CancellationToken);
        Assert.Null(error);
        var entry = Assert.Single(classes);
        Assert.Equal("Probe", entry.Name);
    }

    [Theory]
    [InlineData("echo probe-error 1>&2 & exit /b 7", "probe-error")]
    [InlineData("exit /b 7", "終了コード 7")]
    public async Task 異常終了時は標準エラーか終了コードを返す(string command, string expected)
    {
        var (classes, error) = await new PluginScanHost("").RunProcessAsync(Command(command), TestContext.Current.CancellationToken);
        Assert.Empty(classes);
        Assert.Contains(expected, error);
    }

    [Fact]
    public async Task 結果がJSONでなければ読み取りエラーを返す()
    {
        var (classes, error) = await new PluginScanHost("").RunProcessAsync(Command("echo invalid-json"), TestContext.Current.CancellationToken);
        Assert.Empty(classes);
        Assert.StartsWith("スキャン結果を読めませんでした", error);
    }

    [Fact]
    public async Task 時間切れはプロセスを止めて再試行可能な理由を返す()
    {
        // 入力を閉じるまで待つプロセスを使い、終了時間をプラグインに依存させない。
        var host = new PluginScanHost("", TimeSpan.FromMilliseconds(200));
        var (classes, error) = await host.RunProcessAsync(Command("set /p probe="), TestContext.Current.CancellationToken);
        Assert.Empty(classes);
        Assert.Contains("時間がかかりすぎ", error);
    }

    [Fact]
    public async Task 利用者の中止は時間切れの結果に変換しない()
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new PluginScanHost("").RunProcessAsync(
            Command("set /p probe="), cancellation.Token));
    }

    [Fact]
    public async Task 再試行すべき失敗には印が付き_プラグインの失敗には付かない()
    {
        var host = new PluginScanHost("", TimeSpan.FromMilliseconds(200));
        Assert.True((await host.RunProcessAsync(Command("set /p probe="), TestContext.Current.CancellationToken)).Transient);   // 時間切れ
        Assert.True((await host.RunProcessAsync(Command("echo invalid-json"), TestContext.Current.CancellationToken)).Transient); // 結果を読めない
        Assert.False((await host.RunProcessAsync(Command("exit /b 7"), TestContext.Current.CancellationToken)).Transient);       // プラグインが落ちた
    }

    [Fact]
    public void 一時的な失敗かは印で決め_印のない古いキャッシュは日本語の文で決める()
    {
        // 英語の画面で書かれたキャッシュは、文が英語でも、印で再試行する
        Assert.True(PluginScanService.IsTransient(new PluginFileScan("a.vst3", 1, 64, [], "Stopped because loading took too long", Transient: true)));
        Assert.False(PluginScanService.IsTransient(new PluginFileScan("a.vst3", 1, 64, [], "Could not load (exit code 7)")));
        // 印を足す前のキャッシュ (Transient が無い JSON) は、前と同じく日本語の文で判定する
        var old = System.Text.Json.JsonSerializer.Deserialize<PluginFileScan>(
            """{"Path":"a.vst3","LastWriteTicks":1,"Bitness":64,"Classes":[],"Error":"読み込みに時間がかかりすぎたため中止しました"}""")!;
        Assert.False(old.Transient);
        Assert.True(PluginScanService.IsTransient(old));
        Assert.False(PluginScanService.IsTransient(new PluginFileScan("a.vst3", 1, 64, [], null, Transient: true)));
    }

    [Theory]
    [InlineData("true", true)]
    [InlineData("false", false)]
    public async Task エディタの確認は_最終行の結果を読み取る(string output, bool expected)
    {
        var result = await new PluginScanHost("").RunProbeAsync(Command($"echo plugin-noise& echo {output}"), TestContext.Current.CancellationToken);
        Assert.Equal(new EditorProbeResult(expected, null, Retry: false), result);
    }

    [Fact]
    public async Task エディタの確認で_落ちたものと時間切れは不明にして試し直さず_起動できないときだけ試し直す()
    {
        var host = new PluginScanHost("", probeTimeout: TimeSpan.FromMilliseconds(200));
        var cancellation = TestContext.Current.CancellationToken;

        var crashed = await host.RunProbeAsync(Command("exit /b 7"), cancellation);
        Assert.Null(crashed.HasEditor);
        Assert.Contains("終了コード 7", crashed.Error);
        Assert.False(crashed.Retry);

        var timedOut = await host.RunProbeAsync(Command("set /p probe="), cancellation);
        Assert.Null(timedOut.HasEditor);
        Assert.Contains("時間がかかりすぎ", timedOut.Error);
        Assert.False(timedOut.Retry);

        var missing = Command("echo true");
        missing.FileName = Path.Combine(AppContext.BaseDirectory, Guid.NewGuid() + ".exe");
        var notStarted = await host.RunProbeAsync(missing, cancellation);
        Assert.Null(notStarted.HasEditor);
        Assert.True(notStarted.Retry);
    }

    [Fact]
    public async Task 起動できなければ理由を返す()
    {
        var info = Command("echo []");
        info.FileName = Path.Combine(AppContext.BaseDirectory, Guid.NewGuid() + ".exe");
        var (classes, error) = await new PluginScanHost("").RunProcessAsync(info, TestContext.Current.CancellationToken);
        Assert.Empty(classes);
        Assert.StartsWith("スキャン用の実行ファイルを起動できません", error);
    }
}
