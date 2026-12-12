// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Tumiki.Clap.Interop;

namespace Tumiki.Clap;

// ホスト側 (clap_host と、ホストの拡張) の実装と、プラグインのタイマー
public sealed unsafe partial class ClapPlugin
{
    /// <summary>
    /// clap_host と、ホストの拡張の関数表。表はプロセスに 1 組だけ作って使い回し (解放しない)、どのインスタンスかは
    /// host_data (自分の GCHandle) で見分ける。プラグインは、オーディオスレッドからも呼ぶので、ここではメモリを確保しない。
    /// 例外は、ネイティブ側へ投げると落ちるので、すべてここで止める。
    /// </summary>
    static class HostCallbacks
    {
        static readonly byte* s_name = Utf8.Allocate("Tumiki");
        static readonly byte* s_vendor = Utf8.Allocate("Tumiki");
        static readonly byte* s_url = Utf8.Allocate("");
        static readonly byte* s_version = Utf8.Allocate(typeof(ClapPlugin).Assembly.GetName().Version?.ToString(3) ?? "1.0.0");

        static readonly ClapHostLog* s_log = Allocate<ClapHostLog>();
        static readonly ClapHostThreadCheck* s_threadCheck = Allocate<ClapHostThreadCheck>();
        static readonly ClapHostParams* s_params = Allocate<ClapHostParams>();
        static readonly ClapHostLatency* s_latency = Allocate<ClapHostLatency>();
        static readonly ClapHostTail* s_tail = Allocate<ClapHostTail>();
        static readonly ClapHostState* s_state = Allocate<ClapHostState>();
        static readonly ClapHostGui* s_gui = Allocate<ClapHostGui>();
        static readonly ClapHostTimerSupport* s_timer = Allocate<ClapHostTimerSupport>();
        static readonly ClapHostAudioPorts* s_audioPorts = Allocate<ClapHostAudioPorts>();
        static readonly ClapHostNotePorts* s_notePorts = Allocate<ClapHostNotePorts>();
        static readonly ClapHostPresetLoad* s_presetLoad = Allocate<ClapHostPresetLoad>();

        static HostCallbacks()
        {
            s_log->Log = &Log;
            s_threadCheck->IsMainThread = &IsMainThreadCallback;
            s_threadCheck->IsAudioThread = &IsAudioThreadCallback;
            s_params->Rescan = &ParamsRescan;
            s_params->Clear = &ParamsClear;
            s_params->RequestFlush = &ParamsRequestFlush;
            s_latency->Changed = &LatencyChangedCallback;
            s_tail->Changed = &TailChanged;
            s_state->MarkDirty = &StateMarkDirty;
            s_gui->ResizeHintsChanged = &GuiResizeHintsChanged;
            s_gui->RequestResize = &GuiRequestResize;
            s_gui->RequestShow = &GuiRequestShow;
            s_gui->RequestHide = &GuiRequestHide;
            s_gui->Closed = &GuiClosed;
            s_timer->RegisterTimer = &RegisterTimer;
            s_timer->UnregisterTimer = &UnregisterTimer;
            s_audioPorts->IsRescanFlagSupported = &AudioPortsIsRescanFlagSupported;
            s_audioPorts->Rescan = &AudioPortsRescan;
            s_notePorts->SupportedDialects = &NotePortsSupportedDialects;
            s_notePorts->Rescan = &NotePortsRescan;
            s_presetLoad->OnError = &PresetLoadOnError;
            s_presetLoad->Loaded = &PresetLoadLoaded;
        }

        static T* Allocate<T>() where T : unmanaged => (T*)NativeMemory.AllocZeroed((nuint)sizeof(T));

        public static void Fill(ClapNativeHost* host, void* hostData)
        {
            host->ClapVersion = ClapVersion.Current;
            host->HostData = hostData;
            host->Name = s_name;
            host->Vendor = s_vendor;
            host->Url = s_url;
            host->Version = s_version;
            host->GetExtension = &GetExtension;
            host->RequestRestart = &RequestRestart;
            host->RequestProcess = &RequestProcess;
            host->RequestCallback = &RequestCallback;
        }

        static ClapPlugin? Instance(ClapNativeHost* host)
        {
            if (host == null || host->HostData == null) return null;
            return GCHandle.FromIntPtr((nint)host->HostData).Target as ClapPlugin;
        }

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
        static void* GetExtension(ClapNativeHost* host, byte* id)
        {
            if (Utf8.Equals(id, ClapConstants.ExtLog)) return s_log;
            if (Utf8.Equals(id, ClapConstants.ExtThreadCheck)) return s_threadCheck;
            if (Utf8.Equals(id, ClapConstants.ExtParams)) return s_params;
            if (Utf8.Equals(id, ClapConstants.ExtLatency)) return s_latency;
            if (Utf8.Equals(id, ClapConstants.ExtTail)) return s_tail;
            if (Utf8.Equals(id, ClapConstants.ExtState)) return s_state;
            if (Utf8.Equals(id, ClapConstants.ExtGui)) return s_gui;
            if (Utf8.Equals(id, ClapConstants.ExtTimerSupport)) return s_timer;
            if (Utf8.Equals(id, ClapConstants.ExtAudioPorts)) return s_audioPorts;
            if (Utf8.Equals(id, ClapConstants.ExtNotePorts)) return s_notePorts;
            if (Utf8.Equals(id, ClapConstants.ExtPresetLoad) || Utf8.Equals(id, ClapConstants.ExtPresetLoadCompat)) return s_presetLoad;
            return null;
        }

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
        static void RequestRestart(ClapNativeHost* host)
        {
            try { Instance(host)?.Request(PendingRestart); } catch { }
        }

        // いつも、エンジンが動いている間は毎ブロック処理するので、頼まれても何もしない
        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
        static void RequestProcess(ClapNativeHost* host) { }

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
        static void RequestCallback(ClapNativeHost* host)
        {
            try { Instance(host)?.Request(PendingCallback); } catch { }
        }

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
        static void Log(ClapNativeHost* host, int severity, byte* message)
        {
            try { Instance(host)?.OnLog((ClapLogSeverity)severity, message); } catch { }
        }

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
        static byte IsMainThreadCallback(ClapNativeHost* host)
        {
            try { return Instance(host)?.IsMainThread == true ? (byte)1 : (byte)0; } catch { return 0; }
        }

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
        static byte IsAudioThreadCallback(ClapNativeHost* host) => t_audio ? (byte)1 : (byte)0;

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
        static void ParamsRescan(ClapNativeHost* host, uint flags)
        {
            try { Instance(host)?.OnParamsRescan((ClapParamRescanFlags)flags); } catch { }
        }

        // 自動化やモジュレーションは持たないので、消すものがない
        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
        static void ParamsClear(ClapNativeHost* host, uint id, uint flags) { }

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
        static void ParamsRequestFlush(ClapNativeHost* host)
        {
            // 処理している間は、次の process で渡るので、何もしない
            try
            {
                if (Instance(host) is { } plugin && !plugin.ProcessedRecently) plugin.Request(PendingFlush);
            }
            catch { }
        }

        // 遅延の変化は、プラグインがあわせて動かし直し (request_restart) を頼んでくる。読み直すのは、動かし直したとき
        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
        static void LatencyChangedCallback(ClapNativeHost* host)
        {
            try
            {
                if (Instance(host) is { IsActive: true } plugin) plugin.Request(PendingRestart);
            }
            catch { }
        }

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
        static void TailChanged(ClapNativeHost* host) { }

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
        static void StateMarkDirty(ClapNativeHost* host)
        {
            try
            {
                if (Instance(host) is { } plugin) plugin.StateDirty = true;
            }
            catch { }
        }

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
        static void GuiResizeHintsChanged(ClapNativeHost* host) { }

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
        static byte GuiRequestResize(ClapNativeHost* host, uint width, uint height)
        {
            try
            {
                if (Instance(host) is not { } plugin || width == 0 || height == 0) return 0;
                plugin.OnGuiResizeRequested((int)Math.Min(width, 16384u), (int)Math.Min(height, 16384u));
                return 1;
            }
            catch
            {
                return 0;
            }
        }

        // 埋め込みの窓だけを使うので、表示・非表示はホストが決める
        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
        static byte GuiRequestShow(ClapNativeHost* host) => 0;

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
        static byte GuiRequestHide(ClapNativeHost* host) => 0;

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
        static void GuiClosed(ClapNativeHost* host, byte wasDestroyed) { }

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
        static byte RegisterTimer(ClapNativeHost* host, uint periodMs, uint* timerId)
        {
            try
            {
                if (timerId == null) return 0;
                *timerId = ClapConstants.InvalidId;
                if (Instance(host) is not { } plugin || !plugin.TryRegisterTimer(periodMs, out var id)) return 0;
                *timerId = id;
                return 1;
            }
            catch
            {
                return 0;
            }
        }

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
        static byte UnregisterTimer(ClapNativeHost* host, uint timerId)
        {
            try { return Instance(host)?.TryUnregisterTimer(timerId) == true ? (byte)1 : (byte)0; } catch { return 0; }
        }

        // ポートの構成の変更には対応しない (ノードのポートは、作ったときに決まる)。変わったら、読み込み直しで反映する
        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
        static byte AudioPortsIsRescanFlagSupported(ClapNativeHost* host, uint flag) => 0;

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
        static void AudioPortsRescan(ClapNativeHost* host, uint flags) { }

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
        static uint NotePortsSupportedDialects(ClapNativeHost* host) => (uint)(ClapNoteDialect.Clap | ClapNoteDialect.Midi);

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
        static void NotePortsRescan(ClapNativeHost* host, uint flags) { }

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
        static void PresetLoadOnError(ClapNativeHost* host, uint kind, byte* location, byte* loadKey, int osError, byte* message)
        {
            try { Instance(host)?.OnPresetError(location, osError, message); } catch { }
        }

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
        static void PresetLoadLoaded(ClapNativeHost* host, uint kind, byte* location, byte* loadKey)
        {
            try { Instance(host)?.OnPresetLoaded(kind, location, loadKey); } catch { }
        }
    }

    // ---- タイマー (timer-support) ----

    sealed class TimerEntry(ClapPlugin owner, uint id, int period)
    {
        public readonly ClapPlugin Owner = owner;
        public readonly uint Id = id;
        public readonly int Period = period;
        public Timer? Timer;
        public long Due;
        public int Queued;
        public volatile bool Removed;
    }

    readonly Dictionary<uint, TimerEntry> _timers = [];
    uint _nextTimerId = 1;
    ClapPluginTimerSupport* _timerExt;
    bool _timerExtQueried;

    /// <summary>タイマーを作る (main-thread)。画面スレッドがあれば、そこで呼ぶ。なければ、PumpMainThread のときに、時間の来たものを呼ぶ。</summary>
    bool TryRegisterTimer(uint periodMs, out uint id)
    {
        id = ClapConstants.InvalidId;
        if (_disposed || !IsMainThread) return false;
        var period = (int)Math.Clamp(periodMs, 5u, 60_000u);
        id = _nextTimerId++;
        var entry = new TimerEntry(this, id, period) { Due = Environment.TickCount64 + period };
        if (_mainContext != null)
            entry.Timer = new Timer(static s => ((TimerEntry)s!).Owner.OnTimerTick((TimerEntry)s!), entry, period, period);
        _timers[id] = entry;
        return true;
    }

    bool TryUnregisterTimer(uint id)
    {
        if (!IsMainThread || !_timers.Remove(id, out var entry)) return false;
        entry.Removed = true;
        entry.Timer?.Dispose();
        return true;
    }

    /// <summary>スレッドプールから: 画面スレッドへ渡す。前の分がまだ呼ばれていなければ、重ねて渡さない。</summary>
    void OnTimerTick(TimerEntry entry)
    {
        if (entry.Removed || _disposed || _mainContext == null) return;
        if (Interlocked.Exchange(ref entry.Queued, 1) != 0) return;
        _mainContext.Post(static s =>
        {
            var e = (TimerEntry)s!;
            Volatile.Write(ref e.Queued, 0);
            e.Owner.FireTimer(e);
        }, entry);
    }

    void FireTimer(TimerEntry entry)
    {
        if (entry.Removed || _disposed || _plugin == null) return;
        if (!_timerExtQueried)
        {
            _timerExtQueried = true;
            _timerExt = (ClapPluginTimerSupport*)GetExtension(ClapConstants.ExtTimerSupport);
        }
        if (_timerExt == null || _timerExt->OnTimer == null) return;
        try
        {
            _timerExt->OnTimer(_plugin, entry.Id);
        }
        catch (Exception ex)
        {
            Log?.Invoke(ClapLogSeverity.Error, $"タイマーの処理に失敗しました: {ex.Message}");
        }
    }

    void RunDueTimers()
    {
        if (_timers.Count == 0) return;
        var now = Environment.TickCount64;
        // 呼んだ先で、タイマーを足したり消したりすることがあるので、写しを回す
        foreach (var entry in _timers.Values.ToArray())
        {
            if (entry.Removed || now < entry.Due) continue;
            entry.Due = now + entry.Period;
            FireTimer(entry);
        }
    }

    void StopAllTimers()
    {
        foreach (var entry in _timers.Values)
        {
            entry.Removed = true;
            entry.Timer?.Dispose();
        }
        _timers.Clear();
    }

    /// <summary>テスト用: 動いているタイマーの数。</summary>
    internal int TimerCount => _timers.Count;
}

/// <summary>
/// プラグインからの main-thread への頼みを、画面スレッドへ渡す作業用のスレッド。プラグインはオーディオスレッドからも頼むので、
/// 頼む側は印を付けて、このスレッドを起こすだけにする (メモリを確保しない)。
/// </summary>
internal static class MainThreadPump
{
    static readonly object s_lock = new();
    static readonly List<ClapPlugin> s_plugins = [];
    static readonly AutoResetEvent s_signal = new(false);
    static Thread? s_thread;

    public static void Register(ClapPlugin plugin)
    {
        lock (s_lock)
        {
            s_plugins.Add(plugin);
            if (s_thread != null) return;
            s_thread = new Thread(Loop) { IsBackground = true, Name = "CLAP の main-thread への受け渡し" };
            s_thread.Start();
        }
    }

    public static void Unregister(ClapPlugin plugin)
    {
        lock (s_lock) s_plugins.Remove(plugin);
    }

    public static void Signal() => s_signal.Set();

    static void Loop()
    {
        while (true)
        {
            s_signal.WaitOne();
            ClapPlugin[] plugins;
            lock (s_lock) plugins = [.. s_plugins];
            foreach (var plugin in plugins)
            {
                try { plugin.PostIfPending(); } catch { }
            }
        }
    }
}
