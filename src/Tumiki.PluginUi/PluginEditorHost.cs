// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using Tumiki.Plugins;

namespace Tumiki.PluginUi;

/// <summary>プラグインのエディタ (VST3 の IPlugView / VST2 の effEditOpen) を、WPF の画面に埋め込むための HwndHost。</summary>
public sealed class PluginEditorHost : HwndHost
{
    const int WS_CHILD = 0x40000000;
    const int WS_VISIBLE = 0x10000000;
    const int WS_CLIPSIBLINGS = 0x04000000;
    const int WS_CLIPCHILDREN = 0x02000000;

    // SetThreadDpiAwarenessContext に渡す、DPI 非対応を表す値 (-1)
    static readonly IntPtr DpiContextUnaware = new(-1);

    readonly IPluginEditor _editor;
    readonly float _scale;
    readonly bool _unaware;

    /// <summary>DPI 非対応の子窓として作ったか (「Windows に拡大させる」)。窓の領域などの座標が、画面の倍率ではなく、96 DPI の世界になる。</summary>
    public bool IsUnaware => _unaware;

    /// <param name="scale">プラグインに伝える倍率。</param>
    /// <param name="unaware">true なら、エディタ (子窓とプラグインが作る窓) を DPI 非対応として作り、Windows に拡大させる。</param>
    public PluginEditorHost(IPluginEditor editor, float scale, bool unaware = false)
    {
        _editor = editor;
        _scale = scale;
        _unaware = unaware;
    }

    protected override HandleRef BuildWindowCore(HandleRef hwndParent)
    {
        // 親の窓が DPI 非対応の子を持てるのは、親を作るときに「混在」にしてあった場合だけ (PluginEditorWindow がやる)
        var previous = _unaware ? SetThreadDpiAwarenessContext(DpiContextUnaware) : IntPtr.Zero;
        try
        {
            var size = _editor.GetSize();
            var child = CreateWindowEx(0, "static", "", WS_CHILD | WS_VISIBLE | WS_CLIPSIBLINGS | WS_CLIPCHILDREN,
                0, 0, size.Width, size.Height, hwndParent.Handle, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
            if (child == IntPtr.Zero) throw new InvalidOperationException("エディタ用のウィンドウを作れませんでした");
            _requested = null; // 作り直した窓には、位置を必ず伝える
            _editor.Attach(child, _scale);
            return new HandleRef(this, child);
        }
        finally
        {
            if (_unaware) SetThreadDpiAwarenessContext(previous);
        }
    }

    protected override void DestroyWindowCore(HandleRef hwnd)
    {
        // エディタを外してから、親のウィンドウを壊す (VST3 / VST2 / CLAP のどれも、この順が決まり)
        _editor.Detach();
        DestroyWindow(hwnd.Handle);
    }

    // 最後に頼んだ位置と大きさ
    Rect? _requested;

    /// <summary>
    /// 位置も大きさも変わっていなければ、窓を動かさない。
    /// HwndHost は、同じスレッドのどの窓のレイアウトでも (エンジン動作中の状態欄の更新など)、同じ値のまま SetWindowPos を呼び直す。
    /// JUCE 製のプラグインは、それを「ホストの窓が動いた」とみなして、開いているメニューを閉じてしまう。
    /// 実際の位置とは比べなくてよい (レイアウトが決めた以外の位置と大きさは、HwndHost が WM_WINDOWPOSCHANGING で受け付けない)。
    /// </summary>
    protected override void OnWindowPositionChanged(Rect rcBoundingBox)
    {
        if (_requested == rcBoundingBox) return;
        _requested = rcBoundingBox;
        base.OnWindowPositionChanged(rcBoundingBox);
    }

    Rect? _lastClip;

    /// <summary>
    /// このエディタの窓を、見える範囲 (この部品の左上を原点にした、画面の単位 (DIP) の長方形) だけに切り取る。
    /// プラグインの窓は、本物の Windows の窓なので、WPF のスクロールの枠で切り取られず、枠の外にはみ出して描かれる。
    /// スクロールする枠の中に置くときは、枠が動くたびに、これで切り取る。同じ範囲なら、何もしない (ちらつかないように)。
    /// </summary>
    /// <param name="visible">見える範囲。空 (幅か高さが 0 以下) なら、全部隠す。</param>
    /// <param name="scale">画面の倍率 (DIP → ピクセル)。</param>
    public void ClipTo(Rect visible, double scale)
    {
        if (Handle == IntPtr.Zero || _lastClip == visible) return;
        _lastClip = visible;
        var region = visible.Width <= 0 || visible.Height <= 0
            ? CreateRectRgn(0, 0, 0, 0)
            : CreateRectRgn((int)Math.Floor(visible.Left * scale), (int)Math.Floor(visible.Top * scale),
                (int)Math.Ceiling(visible.Right * scale), (int)Math.Ceiling(visible.Bottom * scale));
        SetWindowRgn(Handle, region, true);   // 領域は、Windows の持ち物になる (こちらで解放しない)
    }

    [DllImport("gdi32.dll")]
    static extern IntPtr CreateRectRgn(int left, int top, int right, int bottom);

    [DllImport("user32.dll")]
    static extern int SetWindowRgn(IntPtr hWnd, IntPtr hRgn, bool redraw);

    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    static extern IntPtr CreateWindowEx(int exStyle, string className, string windowName, int style, int x, int y, int width, int height,
        IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);

    [DllImport("user32.dll", SetLastError = true)]
    static extern bool DestroyWindow(IntPtr hwnd);

    [DllImport("user32.dll")]
    static extern IntPtr SetThreadDpiAwarenessContext(IntPtr dpiContext);
}
