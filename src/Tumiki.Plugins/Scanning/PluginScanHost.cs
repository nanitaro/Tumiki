// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Tumiki.Core.Plugins;
using Tumiki.Plugins.Resources;

namespace Tumiki.Plugins.Scanning;

/// <summary>
/// スキャン用プロセスの結果。<paramref name="Transient"/> は、次のスキャンでもう一度試すべき失敗 (ホストがない・起動できない・時間切れ・結果を読めない)。
/// 一時的かどうかは、エラーの文ではなくこの印で決める (文は表示言語で変わるため)。
/// </summary>
internal readonly record struct ScanHostResult(List<PluginClassEntry> Classes, string? Error, bool Transient)
{
    public static ScanHostResult Failed(string error, bool transient) => new([], error, transient);

    public void Deconstruct(out List<PluginClassEntry> classes, out string? error) => (classes, error) = (Classes, Error);
}

/// <summary>
/// エディタの確認の結果。<paramref name="HasEditor"/> が null なら不明で、<paramref name="Error"/> が理由。
/// <paramref name="Retry"/> は、プラグインに触る前の失敗 (ホストがない・起動できない) で、次のスキャンで試し直すもの。
/// </summary>
internal readonly record struct EditorProbeResult(bool? HasEditor, string? Error, bool Retry);

/// <summary>スキャン用プロセスの起動、結果の取得、中止・時間切れ時の終了を受け持つ。</summary>
internal sealed class PluginScanHost(string hostDirectory, TimeSpan? timeout = null, TimeSpan? probeTimeout = null)
{
    readonly string _hostDirectory = hostDirectory;
    readonly TimeSpan _timeout = timeout ?? TimeSpan.FromSeconds(30);
    readonly TimeSpan _probeTimeout = probeTimeout ?? TimeSpan.FromSeconds(15);

    enum Failure { None, NotStarted, TimedOut, Exited }

    /// <summary>プロセスを 1 回動かした結果。成功なら、最終行が Text に入る。失敗なら、理由が入る。</summary>
    readonly record struct Output(string Text, Failure Failure);

    /// <param name="format">"VST3"、"VST2"、"CLAP" のどれか。</param>
    public async Task<ScanHostResult> RunAsync(string path, int bitness, string format, CancellationToken cancellation)
    {
        var exe = PluginHostPaths.Executable(bitness, _hostDirectory);
        if (!File.Exists(exe)) return ScanHostResult.Failed(string.Format(Strings.Scan_HostMissing, exe), transient: true);

        var option = format switch { "VST2" => "--scan-vst2", "CLAP" => "--scan-clap", _ => "--scan" };
        return await RunProcessAsync(StartInfo(exe, option, path), cancellation);
    }

    /// <summary>
    /// VST3 のクラス 1 つを、エディタを窓に載せて外すところまで、専用のプロセスで確かめる。
    /// 一覧を読むプロセスとは分けるので、ここで落ちても、プラグインは一覧に残る。
    /// </summary>
    public async Task<EditorProbeResult> ProbeEditorAsync(string path, string classId, int bitness, CancellationToken cancellation)
    {
        var exe = PluginHostPaths.Executable(bitness, _hostDirectory);
        if (!File.Exists(exe)) return new EditorProbeResult(null, string.Format(Strings.Scan_HostMissing, exe), Retry: true);
        return await RunProbeAsync(StartInfo(exe, "--probe-editor", path, classId), cancellation);
    }

    static ProcessStartInfo StartInfo(string exe, params string[] arguments)
    {
        var info = new ProcessStartInfo(exe)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var argument in arguments) info.ArgumentList.Add(argument);
        return info;
    }

    internal async Task<EditorProbeResult> RunProbeAsync(ProcessStartInfo info, CancellationToken cancellation)
    {
        var output = await ExecuteAsync(info, _probeTimeout, cancellation);
        if (output.Failure != Failure.None) return new EditorProbeResult(null, output.Text, Retry: output.Failure == Failure.NotStarted);
        try
        {
            return new EditorProbeResult(JsonSerializer.Deserialize<bool>(output.Text), null, Retry: false);
        }
        catch (JsonException ex)
        {
            return new EditorProbeResult(null, string.Format(Strings.Scan_ResultUnreadable, ex.Message), Retry: false);
        }
    }

    internal async Task<ScanHostResult> RunProcessAsync(ProcessStartInfo info, CancellationToken cancellation)
    {
        var output = await ExecuteAsync(info, _timeout, cancellation);
        if (output.Failure != Failure.None) return ScanHostResult.Failed(output.Text, transient: output.Failure != Failure.Exited);
        try
        {
            return new ScanHostResult(JsonSerializer.Deserialize<List<PluginClassEntry>>(output.Text) ?? [], null, false);
        }
        catch (JsonException ex)
        {
            return ScanHostResult.Failed(string.Format(Strings.Scan_ResultUnreadable, ex.Message), transient: true);
        }
    }

    static async Task<Output> ExecuteAsync(ProcessStartInfo info, TimeSpan limit, CancellationToken cancellation)
    {
        using var process = new Process { StartInfo = info };
        try
        {
            process.Start();
        }
        catch (Exception ex)
        {
            return new Output(string.Format(Strings.Scan_HostStartFailed, ex.Message), Failure.NotStarted);
        }

        var stdout = process.StandardOutput.ReadToEndAsync(cancellation);
        var stderr = process.StandardError.ReadToEndAsync(cancellation);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        timeout.CancelAfter(limit);
        try
        {
            await process.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
            try { process.Kill(entireProcessTree: true); } catch { }
            cancellation.ThrowIfCancellationRequested();
            return new Output(Strings.Scan_Timeout, Failure.TimedOut);
        }

        if (process.ExitCode != 0)
        {
            var message = (await stderr).Trim();
            return new Output(message.Length > 0 ? message : string.Format(Strings.Scan_ExitCode, process.ExitCode), Failure.Exited);
        }
        // プラグインが標準出力へ余計な文字を書くことがあるので、結果が置かれる最終行だけを読む
        var lastLine = (await stdout).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).LastOrDefault() ?? "";
        return new Output(lastLine, Failure.None);
    }
}
