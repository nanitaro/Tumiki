// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Tumiki.Lv2.Interop;

namespace Tumiki.Lv2;

/// <summary>プラグインに渡す機能 (feature) と、裏のスレッドでの仕事 (worker 拡張)。</summary>
public sealed unsafe partial class Lv2Plugin
{
    const int WorkRingSize = 256 * 1024;

    readonly object _workLock = new();
    readonly object _sendLock = new();
    readonly AutoResetEvent _workSignal = new(false);
    MessageRing? _workRequests;
    MessageRing? _workResponses;
    byte* _workScratch;
    byte* _responseScratch;
    Lv2WorkerInterface* _worker;
    Lv2StateInterface* _state;
    Thread? _workThread;
    volatile bool _stopWorker;
    Lv2Feature** _stateFeatures;

    void* Self => (void*)GCHandle.ToIntPtr(_self);

    static Lv2Plugin? From(void* handle) => handle == null ? null : GCHandle.FromIntPtr((nint)handle).Target as Lv2Plugin;

    /// <summary>URID とログの機能 (プラグインと画面で共通)。</summary>
    internal (string, nint)[] CommonFeatures(NativeArena arena) =>
    [
        (Lv2Uris.UridMap, (nint)arena.New(new Lv2UridMapFeature { Map = &Lv2Urid.MapCallback })),
        (Lv2Uris.UridUnmap, (nint)arena.New(new Lv2UridUnmapFeature { Unmap = &Lv2Urid.UnmapCallback })),
        (Lv2Uris.LogLog, (nint)arena.New(new Lv2LogFeature
        {
            Handle = Self,
            Printf = (delegate* unmanaged[Cdecl]<void*, uint, byte*, nint, nint, nint, nint, nint, nint, nint, nint, nint, nint, nint, nint, nint, nint, nint, nint, int>)&Lv2Log.Printf,
            VPrintf = &Lv2Log.VPrintf,
        })),
    ];

    /// <summary>オプションの一覧 (key が 0 の項目で終わる)。</summary>
    internal static Lv2Option* Options(NativeArena arena, params ReadOnlySpan<(string Key, object Value)> options)
    {
        var list = (Lv2Option*)arena.Allocate((options.Length + 1) * sizeof(Lv2Option));
        for (int i = 0; i < options.Length; i++)
        {
            var isFloat = options[i].Value is float;
            list[i] = new Lv2Option
            {
                Key = Lv2Urid.Map(options[i].Key),
                Size = 4,
                Type = isFloat ? Urids.Float : Urids.Int,
                Value = isFloat ? arena.New((float)options[i].Value) : arena.New((int)options[i].Value),
            };
        }
        return list;
    }

    Lv2Feature** BuildFeatures()
    {
        // instantiate の中から仕事を頼まれることもあるので、先に用意する
        _workRequests = new MessageRing(WorkRingSize);
        _workResponses = new MessageRing(WorkRingSize);
        _workScratch = (byte*)_arena.Allocate(_workRequests.MaxMessage);
        _responseScratch = (byte*)_arena.Allocate(_workResponses.MaxMessage);

        var mapPath = (nint)_arena.New(new Lv2StateMapPath { AbstractPath = &CopyPath, AbsolutePath = &CopyPath });
        var freePath = (nint)_arena.New(new Lv2StateFreePath { FreePath = &FreePathCallback });
        var schedule = (nint)_arena.New(new Lv2WorkerSchedule { Handle = Self, ScheduleWork = &ScheduleWork });
        var common = CommonFeatures(_arena);
        _stateFeatures = _arena.Features([.. common, (Lv2Uris.StateMapPath, mapPath), (Lv2Uris.StateFreePath, freePath), (Lv2Uris.WorkerSchedule, schedule)]);

        // ブロックの長さは毎回変わりうるので、上限だけを約束する
        var options = Options(_arena,
            (Lv2Uris.MinBlockLength, 0),
            (Lv2Uris.MaxBlockLength, MaxFrames),
            (Lv2Uris.NominalBlockLength, Math.Min(512, MaxFrames)),
            (Lv2Uris.SequenceSize, SequenceCapacity),
            (Lv2Uris.ParamSampleRate, (float)SampleRate));
        return _arena.Features([.. common,
            (Lv2Uris.Options, (nint)options),
            (Lv2Uris.BoundedBlockLength, 0),
            (Lv2Uris.WorkerSchedule, schedule),
            (Lv2Uris.StateMapPath, mapPath),
            (Lv2Uris.StateFreePath, freePath),
            (Lv2Uris.StateLoadDefault, 0),
            (Lv2Uris.StateThreadSafeRestore, 0),
            (Lv2Uris.IsLive, 0)]);
    }

    void QueryInterfaces()
    {
        _state = (Lv2StateInterface*)ExtensionData(Lv2Uris.StateInterface);
        _programs = (Lv2ProgramsInterface*)ExtensionData(Lv2Uris.ProgramsInterface);
        var worker = (Lv2WorkerInterface*)ExtensionData(Lv2Uris.WorkerInterface);
        if (worker == null || worker->Work == null) return;
        _worker = worker;
        _workThread = new Thread(WorkLoop) { IsBackground = true, Name = "LV2 worker" };
        _workThread.Start();
        _workSignal.Set();
    }

    // ---- worker ----

    void WorkLoop()
    {
        while (true)
        {
            _workSignal.WaitOne();
            while (!_stopWorker)
            {
                lock (_workLock)
                {
                    if (!_workRequests!.TryRead(_workScratch, out _, out var size)) break;
                    _worker->Work(_handle, &Respond, Self, size, _workScratch);
                }
            }
            if (_stopWorker) return;
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    static int ScheduleWork(void* handle, uint size, void* data)
    {
        try
        {
            if (From(handle) is not { } plugin || plugin._disposed) return Lv2WorkerStatus.ErrorUnknown;
            if (t_audio || plugin._worker == null)
            {
                // オーディオスレッドから、または作っている途中 (まだ仕事の関数が分からない) なら、裏のスレッドに任せる
                if (!plugin._workRequests!.TryWrite(0, data, size)) return Lv2WorkerStatus.ErrorNoSpace;
                plugin._workSignal.Set();
                return Lv2WorkerStatus.Success;
            }
            // 状態の復元などの、リアルタイムでないところからは、その場で行う (worker 拡張の決まりで認められている)
            lock (plugin._workLock) return plugin._worker->Work(plugin._handle, &Respond, handle, size, data);
        }
        catch
        {
            return Lv2WorkerStatus.ErrorUnknown;
        }
    }

    /// <summary>仕事の結果を、オーディオスレッドへ返す。work の中から呼ばれるので、_workLock の中にいる (書き手は 1 人)。</summary>
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    static int Respond(void* handle, uint size, void* data)
    {
        try
        {
            return From(handle)?._workResponses is { } ring && ring.TryWrite(0, data, size) ? Lv2WorkerStatus.Success : Lv2WorkerStatus.ErrorNoSpace;
        }
        catch
        {
            return Lv2WorkerStatus.ErrorUnknown;
        }
    }

    void DeliverWorkResponses()
    {
        if (_worker == null) return;
        if (_worker->WorkResponse != null)
            while (_workResponses!.TryRead(_responseScratch, out _, out var size)) _worker->WorkResponse(_handle, size, _responseScratch);
        if (_worker->EndRun != null) _worker->EndRun(_handle);
    }

    /// <summary>裏のスレッドを止める。10 秒待っても仕事が終わらなければ false。</summary>
    bool StopWorker()
    {
        _stopWorker = true;
        _workSignal.Set();
        if (_workThread != null && !_workThread.Join(10_000)) return false;
        _workThread = null;
        _workSignal.Dispose();
        return true;
    }

    // ---- 画面側のスレッドからプラグインへ ----

    /// <summary>プラグインの atom のポートへメッセージを送る (次の Process で渡る)。書き手が重ならないよう、ここでだけ書く。</summary>
    internal bool SendToPlugin(uint port, void* atom, uint size)
    {
        if (port >= _sequences.Length || !Info.Ports[(int)port].IsInput || _sequences[port] == null) return false;
        lock (_sendLock) return _toPlugin.TryWrite(port, atom, size);
    }

    // ---- 状態の中のパス ----
    // プロジェクトのファイルは 1 つで、プラグインごとのフォルダを持たないので、パスはそのまま (絶対パスで) 保存する

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    static byte* CopyPath(void* handle, byte* path)
    {
        try { return path == null ? null : NativeText.Allocate(NativeText.Read(path)); } catch { return null; }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    static void FreePathCallback(void* handle, byte* path) => NativeMemory.Free(path);

    // ---- 専用画面 ----

    Lv2Module? _uiModule;
    Lv2Ui? _ui;

    /// <summary>
    /// 専用画面を作って、parent の窓に載せる。すでにあれば閉じてから作る。
    /// 画面の DLL は、プラグインを破棄するまで読み込んだままにする (窓のクラスやタイマーを残すものがあり、閉じてすぐ手放すと落ちる)。
    /// </summary>
    public Lv2Ui OpenUi(nint parent, double scale)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var info = Info.Ui ?? throw new InvalidOperationException("このプラグインには、使える専用画面がありません");
        CloseUi();
        _uiModule ??= Lv2Module.Load(info.BinaryPath);
        _toUi.Clear();
        _uiOpen = true;
        try
        {
            return _ui = new Lv2Ui(this, info, _uiModule, parent, scale);
        }
        catch
        {
            _uiOpen = false;
            throw;
        }
    }

    public void CloseUi()
    {
        _uiOpen = false;
        var ui = _ui;
        _ui = null;
        ui?.Destroy();
    }

    // Lv2Ui から使うもの
    internal void* Handle => _handle;

    internal Lv2Descriptor* Descriptor => _descriptor;

    internal MessageRing ToUi => _toUi;

    internal float ReadControl(int port) => Volatile.Read(ref _controls[port]);

    internal void WriteControl(int port, float value) => Volatile.Write(ref _controls[port], value);
}
