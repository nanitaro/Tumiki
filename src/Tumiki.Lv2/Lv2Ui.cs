// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Tumiki.Lv2.Interop;

namespace Tumiki.Lv2;

/// <summary>
/// プラグインの専用画面 (ui:WindowsUI)。作るのも、Idle も、閉じるのも、同じ画面スレッドから。
/// 画面とプラグインの値のやり取りは、ホストが仲立ちする: 画面の操作は write_function で、プラグインの値の変化は port_event で渡る。
/// </summary>
public sealed unsafe partial class Lv2Ui
{
    const uint InvalidPort = uint.MaxValue;

    readonly Lv2Plugin _plugin;
    readonly NativeArena _arena = new();
    readonly Lv2UiDescriptor* _descriptor;
    readonly float[] _sent;
    readonly byte* _scratch;
    readonly Lv2UiIdleInterface* _idle;
    readonly Lv2UiResize* _resize;
    readonly Lv2ProgramsUiInterface* _programs;
    GCHandle _self;
    void* _handle;
    nint _widget;
    (int Width, int Height)? _requested;
    bool _settingSize;
    // 画面を作ったときの、スレッドの DPI の扱い。「Windows に拡大させる」では、作る間だけ DPI 非対応になっている
    readonly nint _dpiContext = GetThreadDpiAwarenessContext();

    internal Lv2Ui(Lv2Plugin plugin, Lv2UiInfo info, Lv2Module module, nint parent, double scale)
    {
        _plugin = plugin;
        CanResize = info.CanResize;
        _sent = new float[plugin.Info.Ports.Count];
        Array.Fill(_sent, float.NaN);
        _descriptor = module.FindUi(info.Uri);
        if (_descriptor == null)
        {
            _arena.Dispose();
            throw new InvalidDataException($"DLL の中に、画面「{info.Uri}」がありません: {info.BinaryPath}");
        }
        _self = GCHandle.Alloc(this);
        try
        {
            var self = (void*)GCHandle.ToIntPtr(_self);
            _scratch = (byte*)_arena.Allocate(plugin.ToUi.MaxMessage);
            var options = Lv2Plugin.Options(_arena,
                (Lv2Uris.ParamSampleRate, (float)plugin.SampleRate),
                (Lv2Uris.UiScaleFactor, (float)scale),
                (Lv2Uris.UiUpdateRate, 30f));
            var features = _arena.Features([.. plugin.CommonFeatures(_arena),
                (Lv2Uris.UiParent, parent),
                (Lv2Uris.UiResize, (nint)_arena.New(new Lv2UiResize { Handle = self, Resize = &ResizeCallback })),
                (Lv2Uris.UiPortMap, (nint)_arena.New(new Lv2UiPortMap { Handle = self, PortIndex = &PortIndexCallback })),
                (Lv2Uris.UiPortSubscribe, (nint)_arena.New(new Lv2UiPortSubscribe { Handle = self, Subscribe = &SubscribeCallback, Unsubscribe = &SubscribeCallback })),
                (Lv2Uris.UiTouch, (nint)_arena.New(new Lv2UiTouch { Handle = self, Touch = &TouchCallback })),
                (Lv2Uris.UiIdleInterface, 0),
                (Lv2Uris.UiMakeResident, 0),
                (Lv2Uris.Options, (nint)options),
                (Lv2Uris.InstanceAccess, (nint)plugin.Handle),
                (Lv2Uris.DataAccess, (nint)_arena.New(new Lv2ExtensionDataFeature { DataAccess = plugin.Descriptor->ExtensionData }))]);

            void* widget = null;
            _handle = _descriptor->Instantiate(_descriptor, _arena.Text(plugin.Info.Uri), _arena.Text(info.BundlePath + Path.DirectorySeparatorChar), &WriteCallback, self, &widget, features);
            if (_handle == null) throw new InvalidOperationException("プラグインの画面を作れませんでした");
            _widget = (nint)widget;

            if (_descriptor->ExtensionData != null)
            {
                _idle = (Lv2UiIdleInterface*)_descriptor->ExtensionData(_arena.Text(Lv2Uris.UiIdleInterface));
                _resize = (Lv2UiResize*)_descriptor->ExtensionData(_arena.Text(Lv2Uris.UiResize));
                _programs = (Lv2ProgramsUiInterface*)_descriptor->ExtensionData(_arena.Text(Lv2Uris.ProgramsUiInterface));
            }
            // 開いたときの値を、すべて画面に知らせる
            SendControls();
        }
        catch
        {
            Destroy();
            throw;
        }
    }

    /// <summary>
    /// 画面の関数は、作ったときと同じ DPI の扱いで呼ぶ。違うままで呼ぶと、窓の大きさが画面の倍率の分だけ違って読める。
    /// (ADLplug が開き直すたびに育った件は、これだけでは直らず、閉じる前の <see cref="RestoreWidgetSize"/> で直った。)
    /// </summary>
    DpiScope EnterDpi() => new(_dpiContext);

    readonly ref struct DpiScope(nint context)
    {
        readonly nint _previous = SetThreadDpiAwarenessContext(context);

        public void Dispose() => SetThreadDpiAwarenessContext(_previous);
    }

    public bool CanResize { get; }

    /// <summary>プラグインが大きさを変えたいと言ってきた (画面スレッドから)。</summary>
    public event Action<int, int>? SizeRequested;

    /// <summary>画面の大きさ (ピクセル)。頼まれた大きさがなければ、作られた子窓を測る。分からなければ null。</summary>
    public (int Width, int Height)? GetSize()
    {
        if (_requested is { } requested) return requested;
        using var dpi = EnterDpi();
        return _widget != 0 && GetWindowRect(_widget, out var r) && r.Right > r.Left && r.Bottom > r.Top ? (r.Right - r.Left, r.Bottom - r.Top) : null;
    }

    public void SetSize(int width, int height)
    {
        if (_handle == null || width <= 0 || height <= 0) return;
        using var dpi = EnterDpi();
        _settingSize = true;
        try
        {
            if (_resize != null && _resize->Resize != null) _resize->Resize(_handle, width, height);
            if (_widget != 0) SetWindowPos(_widget, 0, 0, 0, width, height, SwpNoZOrder | SwpNoActivate | SwpNoMove);
            _requested = (width, height);
        }
        finally
        {
            _settingSize = false;
        }
    }

    /// <summary>30 ms ごとに呼ぶ。プラグインの値の変化とメッセージを画面へ渡し、画面を進める。</summary>
    public void Idle()
    {
        if (_handle == null) return;
        using var dpi = EnterDpi();
        SendControls();
        // 届き続けても、画面が固まらないように、1 回の数を限る
        for (int i = 0; i < 1024 && _handle != null && _plugin.ToUi.TryRead(_scratch, out var port, out var size); i++)
            if (_descriptor->PortEvent != null) _descriptor->PortEvent(_handle, port, size, Urids.EventTransfer, _scratch);
        if (_handle != null && _idle != null && _idle->Idle != null) _idle->Idle(_handle);
    }

    void SendControls()
    {
        if (_descriptor->PortEvent == null) return;
        var ports = _plugin.Info.Ports;
        for (int i = 0; i < ports.Count && _handle != null; i++)
        {
            if (ports[i].Type != Lv2PortType.Control) continue;
            var value = _plugin.ReadControl(i);
            // NaN どうしも同じとみなす
            if (value.Equals(_sent[i]) && !float.IsNaN(value)) continue;
            if (!float.IsFinite(value)) continue;
            _sent[i] = value;
            _descriptor->PortEvent(_handle, (uint)i, sizeof(float), 0, &value);
        }
    }

    internal void SelectProgram(uint bank, uint program)
    {
        using var dpi = EnterDpi();
        if (_handle != null && _programs != null && _programs->SelectProgram != null) _programs->SelectProgram(_handle, bank, program);
    }

    /// <summary>
    /// 閉じる前に、今の大きさを画面へ伝え直す。JUCE 製の画面は、自分のタイマーの中でも大きさを読み (DPI の扱いが違うので、倍率の分だけ大きく読める)、
    /// 閉じたあとも部品を取っておいて、次に開くときにその大きさで使い回す。窓の大きさは変わっていないので、1 ピクセル変えて戻し、知らせを届ける。
    /// </summary>
    void RestoreWidgetSize()
    {
        if (!GetWindowRect(_widget, out var r) || r.Right <= r.Left || r.Bottom <= r.Top) return;
        const uint flags = SwpNoZOrder | SwpNoActivate | SwpNoMove;
        SetWindowPos(_widget, 0, 0, 0, r.Right - r.Left, r.Bottom - r.Top + 1, flags);
        SetWindowPos(_widget, 0, 0, 0, r.Right - r.Left, r.Bottom - r.Top, flags);
    }

    internal void Destroy()
    {
        using var dpi = EnterDpi();
        var handle = _handle;
        // 先に隠してから片付けさせる。見えている窓を壊すと、その途中で WM_SHOWWINDOW が届き、x42 の画面 (dpl など) は、
        // 解放済みの描画用のメモリをもう一度解放して、プロセスごと落ちる (ヒープの破壊)
        if (handle != null && _widget != 0)
        {
            ShowWindow(_widget, SwHide);
            RestoreWidgetSize();
        }
        _handle = null;
        try
        {
            if (handle != null && _descriptor->Cleanup != null) _descriptor->Cleanup(handle);
        }
        finally
        {
            _widget = 0;
            _arena.Dispose();
            if (_self.IsAllocated) _self.Free();
        }
    }

    static Lv2Ui? From(void* handle) => handle == null ? null : GCHandle.FromIntPtr((nint)handle).Target as Lv2Ui;

    /// <summary>画面での操作。制御ポートは float、atom のポートは atom (eventTransfer / atomTransfer)。</summary>
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    static void WriteCallback(void* controller, uint port, uint size, uint protocol, void* buffer)
    {
        try
        {
            if (From(controller) is not { } ui || buffer == null || port >= ui._sent.Length) return;
            if (protocol == 0 || protocol == Urids.UiFloatProtocol)
            {
                var info = ui._plugin.Info.Ports[(int)port];
                var value = size == sizeof(float) ? *(float*)buffer : float.NaN;
                if (info is not { Type: Lv2PortType.Control, IsInput: true } || !float.IsFinite(value)) return;
                // 自分で動かした値は、画面へ送り返さない (つまみが戻って見えることがある)
                ui._sent[port] = value;
                ui._plugin.WriteControl((int)port, value);
            }
            else if (protocol == Urids.EventTransfer || protocol == Urids.AtomTransfer)
            {
                if (size >= sizeof(Lv2Atom) && ((Lv2Atom*)buffer)->Size <= size - sizeof(Lv2Atom)) ui._plugin.SendToPlugin(port, buffer, size);
            }
        }
        catch
        {
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    static int ResizeCallback(void* handle, int width, int height)
    {
        try
        {
            if (From(handle) is not { } ui || width is <= 0 or > 16384 || height is <= 0 or > 16384) return 1;
            ui._requested = (width, height);
            // ホストが伝えた大きさの返事は、知らせない (伝え合いが続いてしまう)
            if (!ui._settingSize) ui.SizeRequested?.Invoke(width, height);
            return 0;
        }
        catch
        {
            return 1;
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    static uint PortIndexCallback(void* handle, byte* symbol)
    {
        try
        {
            var name = NativeText.Read(symbol);
            return From(handle)?._plugin.Info.Ports.FirstOrDefault(p => p.Symbol == name) is { } port ? (uint)port.Index : InvalidPort;
        }
        catch
        {
            return InvalidPort;
        }
    }

    /// <summary>値の変化は、頼まれなくても全部のポートについて知らせているので、受け取るだけ。</summary>
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    static uint SubscribeCallback(void* handle, uint port, uint protocol, Lv2Feature** features) => 0;

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    static void TouchCallback(void* handle, uint port, byte grabbed)
    {
    }

    const int SwHide = 0;
    const uint SwpNoMove = 0x2, SwpNoZOrder = 0x4, SwpNoActivate = 0x10;

    [StructLayout(LayoutKind.Sequential)]
    struct Rect
    {
        public int Left, Top, Right, Bottom;
    }

    [LibraryImport("user32.dll")]
    private static partial nint GetThreadDpiAwarenessContext();

    [LibraryImport("user32.dll")]
    private static partial nint SetThreadDpiAwarenessContext(nint context);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool ShowWindow(nint hwnd, int command);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetWindowRect(nint hwnd, out Rect rect);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetWindowPos(nint hwnd, nint after, int x, int y, int width, int height, uint flags);
}
