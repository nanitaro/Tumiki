// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Diagnostics;
using System.Globalization;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using Tumiki.Bridge;
using Tumiki.Core.Localization;
using Tumiki.Core.Logging;

namespace Tumiki.Plugins;

/// <summary>
/// ブリッジのプロセス、パイプ、共有メモリ、同期イベントを所有する。
/// 起動と終了は制御側で行い、音声処理側は作成済みの資源を読むだけにする。
/// </summary>
internal sealed partial class BridgeConnection : IDisposable
{
    Process? _process;
    BridgeChannel? _channel;
    BridgeShm? _shm;
    EventWaitHandle? _request;
    EventWaitHandle? _response;
    EventHandler? _onExited;

    public string SessionName { get; private set; } = "";

    public Process? Process => _process;
    public BridgeChannel? Channel => _channel;
    public BridgeShm? SharedMemory => Volatile.Read(ref _shm);
    public EventWaitHandle? Request => _request;
    public EventWaitHandle? Response => _response;

    public bool IsAlive => _process is { HasExited: false } && _channel is { IsClosed: false };

    public BridgeChannel Start(string host, TimeSpan connectTimeout, Action<int, byte[]> notificationHandler, EventHandler onExited)
    {
        SessionName = Guid.NewGuid().ToString("N");
        var pipe = CreatePipe(BridgeNames.Pipe(SessionName));
        try
        {
            var info = new ProcessStartInfo(host) { UseShellExecute = false, CreateNoWindow = true };
            info.ArgumentList.Add("--bridge");
            info.ArgumentList.Add(SessionName);
            // エディタ窓のメニューなどを、本体と同じ言語で出させる (x86 のブリッジは UserData の場所が違うので、決めた結果を渡す)
            info.Environment[UiLanguage.EnvironmentVariable] = CultureInfo.CurrentUICulture.Name;
            var process = System.Diagnostics.Process.Start(info) ?? throw new InvalidOperationException("ブリッジを起動できません");
            process.EnableRaisingEvents = true;
            process.Exited += onExited;
            _onExited = onExited;
            _process = process;

            if (!WaitForClient(pipe, process.Id, connectTimeout))
                throw new TimeoutException(process.HasExited ? $"ブリッジが起動直後に終了しました (終了コード {process.ExitCode})" : "ブリッジが接続してきません");

            var channel = new BridgeChannel(pipe) { NotificationHandler = notificationHandler };
            _channel = channel;
            channel.Start();
            return channel;
        }
        catch
        {
            // Channel へ渡す前の失敗でも、待ち受け中のパイプを残さない。
            pipe.Dispose();
            throw;
        }
    }

    /// <summary>
    /// ブリッジとの制御用のパイプを作る。既定の権限では Everyone と匿名にも読み取りの接続が許されるので、
    /// 同じ PC の別のユーザーが先に繋ぐと、最初に送る設定 (プラグインのパスや状態) を読まれてしまう。そのため、自分のユーザーだけにする。
    /// 同じ名前のパイプがすでにあるとき (先に作られて待ち伏せされたとき) は、作成を失敗させる。
    /// </summary>
    internal static NamedPipeServerStream CreatePipe(string name) =>
        new(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly | PipeOptions.FirstPipeInstance);

    /// <summary>
    /// 起動したブリッジ (プロセス ID が <paramref name="expectedProcessId"/>) が繋いでくるまで待つ。
    /// 別のプロセスが先に繋いだときは、何も送らずに切って待ち直す (割り込まれても、正規のブリッジが後から繋げるように)。
    /// 時間内に正規のブリッジが繋がなければ false。
    /// </summary>
    internal static bool WaitForClient(NamedPipeServerStream pipe, int expectedProcessId, TimeSpan timeout)
    {
        var deadline = Stopwatch.GetTimestamp() + (long)(timeout.TotalSeconds * Stopwatch.Frequency);
        while (true)
        {
            var remaining = TimeSpan.FromSeconds((double)(deadline - Stopwatch.GetTimestamp()) / Stopwatch.Frequency);
            if (remaining <= TimeSpan.Zero || !pipe.WaitForConnectionAsync().Wait(remaining)) return false;

            if (GetNamedPipeClientProcessId(pipe.SafePipeHandle, out var clientId) && clientId == (uint)expectedProcessId)
                return true;

            AppLog.Warning("ブリッジ", $"起動したブリッジ (プロセス ID {expectedProcessId}) ではないプロセス (プロセス ID {clientId}) がパイプに繋いだため、切断しました");
            pipe.Disconnect();
        }
    }

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetNamedPipeClientProcessId(SafePipeHandle pipe, out uint clientProcessId);

    public void OpenAudioBuffers(NodeInfoDto node, int capacity)
    {
        _shm = new BridgeShm(BridgeNames.Shm(SessionName), node.AudioInputs, node.AudioOutputs, capacity, create: false);
        _request = EventWaitHandle.OpenExisting(BridgeNames.Request(SessionName));
        _response = EventWaitHandle.OpenExisting(BridgeNames.Response(SessionName));
    }

    public void Dispose()
    {
        var channel = _channel;
        _channel = null;
        if (channel != null)
        {
            try { if (!channel.IsClosed) channel.Call(BridgeOp.Shutdown, BridgeJson.Empty, TimeSpan.FromSeconds(2)); } catch { }
            channel.Dispose();
        }
        var process = _process;
        _process = null;
        if (process != null)
        {
            process.Exited -= _onExited;
            try { if (!process.WaitForExit(2000)) process.Kill(entireProcessTree: true); } catch { }
            process.Dispose();
        }
        _onExited = null;
        var shm = Interlocked.Exchange(ref _shm, null);
        shm?.Dispose();
        _request?.Dispose();
        _response?.Dispose();
        _request = null;
        _response = null;
    }
}
