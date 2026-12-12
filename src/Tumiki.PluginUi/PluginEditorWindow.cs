// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Tumiki.Plugins;
using Tumiki.PluginUi.Resources;

namespace Tumiki.PluginUi;

/// <summary>
/// プラグインのエディタを表示する窓。閉じるときに、エディタを先に外して破棄する。
/// プログラム (内蔵プリセット) が 2 個以上あるプラグインには、上端に選択欄を出せる (出すかどうかは ProgramStrip の規則と、利用者の選択)。
/// タイトルバーの右クリックのメニューに「表示スケール」と「プログラムの選択欄を表示」を足す (プラグインごとに DPI の扱いが違うため)。
/// </summary>
public sealed class PluginEditorWindow : Window
{
    const int WM_SYSCOMMAND = 0x0112;
    const int WM_SIZING = 0x0214;
    const int WM_ENTERSIZEMOVE = 0x0231;
    const int WM_EXITSIZEMOVE = 0x0232;
    const uint MF_STRING = 0x0000;
    const uint MF_POPUP = 0x0010;
    const uint MF_SEPARATOR = 0x0800;
    const uint MF_BYCOMMAND = 0x0000;
    const uint MF_CHECKED = 0x0008;
    const uint MF_UNCHECKED = 0x0000;

    // システムメニューの項目の番号。下位 4 ビットは Windows が使うので、16 刻みにする
    const int MenuIdBase = 0x1000;
    const int MenuIdStep = 0x10;
    // 「プログラムの選択欄を表示」の番号 (表示スケールの項目の手前で、重ならない)
    const int MenuIdProgramStrip = MenuIdBase - MenuIdStep;

    // DPI 非対応の子窓を持てる窓にするための、スレッドの設定 (窓を作る前に「混在」にしておく)
    const int HostingBehaviorMixed = 1;

    readonly IPluginNode _node;
    readonly DispatcherTimer? _idle;
    readonly List<string> _modes = [EditorScale.Auto];
    readonly DockPanel _root = new();
    readonly EditorSizeFollower _size = new();
    IPluginEditor? _editor;
    PluginEditorHost? _host;
    string _mode;
    float _dpi = 1f;
    bool _resizing;
    bool _closed;
    int _previousHosting = -2;
    IntPtr _scaleMenu;

    // 上端の選択欄 (作れないプラグインでは null)
    readonly bool? _showProgramsChoice;
    PluginProgramStrip? _programStrip;
    IntPtr _systemMenu;

    /// <param name="scaleMode">前に選んだ表示スケール (EditorScale の値)。空なら自動。</param>
    /// <param name="showPrograms">前に選んだ、プログラムの選択欄の表示。null なら選んでいない (ProgramStrip の既定に従う)。</param>
    public PluginEditorWindow(IPluginNode node, IPluginEditor editor, string? scaleMode = null, bool? showPrograms = null)
    {
        _node = node;
        _editor = editor;
        _showProgramsChoice = showPrograms;
        if (node.CanSendEditorScale) _modes.AddRange(EditorScale.FixedScales.Select(EditorScale.FromFixed));
        _modes.Add(EditorScale.System);
        _mode = _modes.Contains(EditorScale.Normalize(scaleMode)) ? EditorScale.Normalize(scaleMode) : EditorScale.Auto;

        Title = $"{node.Name} ({node.Format})";
        SizeToContent = SizeToContent.WidthAndHeight;
        ResizeMode = editor.CanResize ? ResizeMode.CanResize : ResizeMode.CanMinimize;
        ShowInTaskbar = true;

        // 窓のハンドルを作る前に「混在」にしておく (あとで DPI 非対応のエディタを子窓に持てるようにするため)。ハンドルができたら元に戻す
        try { _previousHosting = SetThreadDpiHostingBehavior(HostingBehaviorMixed); } catch { }

        // VST3 の Idle は空なので、タイマー自体を作らない。VST2 の呼び出し頻度は維持する。
        if (node.Format != "VST3")
        {
            _idle = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(30) };
            _idle.Tick += (_, _) => _editor?.Idle();
        }

        // ハンドルができて、画面の DPI がわかってから、エディタを載せる
        SourceInitialized += (_, _) => Attach();
        Loaded += (_, _) => UpdateProgramStripPolling();
        IsVisibleChanged += (_, _) => UpdateProgramStripPolling();
        StateChanged += (_, _) =>
        {
            // 最大化したら、エディタを窓いっぱいに広げて、その大きさをプラグインへ伝える
            if (WindowState == WindowState.Maximized) BeginUserSizing();
            UpdateProgramStripPolling();
        };
        DpiChanged += (_, e) =>
        {
            _dpi = (float)e.NewDpi.DpiScaleX;
            // 倍率を固定にしている・Windows に拡大させているときは、画面の倍率を伝えない
            if (_mode == EditorScale.Auto) _editor?.SetScale(_dpi);
        };
        Closed += (_, _) =>
        {
            _closed = true;
            _idle?.Stop();
            _programStrip?.Dispose();
            // HwndHost を外して (エディタを Detach して) から、ノードにエディタを返す
            _root.Children.Clear();
            Content = null;
            _host?.Dispose();
            _host = null;
            if (_editor != null) _node.ReleaseEditor(_editor);
            _editor = null;
        };
    }

    /// <summary>利用者が表示スケールを変えた (EditorScale の値)。窓は、すでにエディタを作り直している。</summary>
    public event EventHandler<string>? ScaleModeChanged;

    /// <summary>利用者がプログラムの選択欄を出した (true)・隠した (false)。</summary>
    public event EventHandler<bool>? ProgramStripChanged;

    bool ProgramStripVisible => _programStrip is { Visibility: Visibility.Visible };

    /// <summary>プラグインのピクセルを、WPF の単位 (DIP) にするための割り算の数。Windows に拡大させるときは、拡大を任せるので 1。</summary>
    float PixelScale => _mode == EditorScale.System ? 1f : _dpi;

    /// <summary>プラグインに伝える倍率。Windows に拡大させるときは、プラグインは 96 DPI の世界にいるので 1。</summary>
    float ContentScale => _mode == EditorScale.System ? 1f
        : EditorScale.TryGetFixed(_mode, out var fixedScale) ? fixedScale
        : _dpi;

    void Attach()
    {
        if (_previousHosting != -2)
        {
            try { SetThreadDpiHostingBehavior(_previousHosting); } catch { }
            _previousHosting = -2;
        }
        _dpi = (float)VisualTreeHelper.GetDpi(this).DpiScaleX;

        BuildProgramStrip();
        Content = _root;
        AddScaleMenu();
        // メニューの項目と、窓の大きさの変更 (縁のドラッグ) を受ける
        HwndSource.FromHwnd(new WindowInteropHelper(this).Handle)?.AddHook(WndProc);
        AttachEditor();
        _idle?.Start();
        UpdateProgramStripPolling();
    }

    /// <summary>今のエディタを、窓に載せる (最初と、表示スケールを変えたあと)。</summary>
    void AttachEditor()
    {
        var editor = _editor!;
        _size.Reset();
        _host = new PluginEditorHost(editor, ContentScale, unaware: _mode == EditorScale.System);
        var size = editor.GetSize();
        _host.Width = size.Width / PixelScale;
        _host.Height = size.Height / PixelScale;
        _root.Children.Add(_host);

        editor.Resized += (width, height) =>
        {
            if (ReferenceEquals(editor, _editor)) OnPluginResized(width, height);
        };
        _host.SizeChanged += (_, e) =>
        {
            // 窓をプラグインに合わせている間の大きさの変化は、プラグインから来たものなので、伝え返さない
            if (_resizing || _editor == null || !_editor.CanResize || !_size.UserSized) return;
            // 利用者が窓を広げた。プラグインが受け入れられる大きさに直して伝える
            var fitted = _editor.ConstrainSize((int)Math.Round(e.NewSize.Width * PixelScale), (int)Math.Round(e.NewSize.Height * PixelScale));
            if (_size.ShouldSendToPlugin(fitted.Width, fitted.Height, Environment.TickCount64))
                _editor.SetSize(fitted.Width, fitted.Height);
        };

        // 倍率を伝えたあとの大きさは、開いてからでないとわからない (プラグインが大きさを変えるのを待つ)
        var attached = _host;
        Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, () =>
        {
            if (!ReferenceEquals(attached, _host) || _editor == null) return;
            var current = _editor.GetSize();
            if (current.Width > 0 && current.Height > 0) ApplySize(current.Width, current.Height);
            _size.Start(current.Width > 0 && current.Height > 0 ? current : size);
        });
    }

    /// <summary>プラグインが大きさを変えるよう求めてきた。窓をエディタの大きさに合わせ直す。</summary>
    void OnPluginResized(int widthPx, int heightPx)
    {
        if (_closed || _host == null || !_size.OnPluginSize(widthPx, heightPx, Environment.TickCount64)) return;
        // 最大化のまま、または利用者が縁を動かしたあと (WPF が SizeToContent を Manual にする) では、窓が広がらず、エディタが切れる
        if (WindowState == WindowState.Maximized) WindowState = WindowState.Normal;
        ApplySize(widthPx, heightPx);
        SizeToContent = SizeToContent.WidthAndHeight;
    }

    /// <summary>利用者が窓の縁を動かし始めた・最大化した。大きさを変えられるエディタなら、窓いっぱいに広げる (その大きさは SizeChanged でプラグインへ伝える)。</summary>
    void BeginUserSizing()
    {
        if (_host == null || _editor == null || !_size.BeginUserSizing(_editor.CanResize)) return;
        // 先に Manual にして、今の窓の大きさを保つ (中身に合わせたままエディタの大きさを外すと、窓が縮む)
        SizeToContent = SizeToContent.Manual;
        _host.Width = double.NaN;
        _host.Height = double.NaN;
    }

    void ApplySize(int widthPx, int heightPx)
    {
        if (_host == null) return;
        _resizing = true;
        try
        {
            _host.Width = widthPx / PixelScale;
            _host.Height = heightPx / PixelScale;
        }
        finally
        {
            _resizing = false;
        }
    }

    // ---- 表示スケール ----

    /// <summary>メニューで選ばれた表示スケールに変えて、エディタを作り直す (倍率は、開く前に伝えないと効かないプラグインが多いため)。</summary>
    void ChangeMode(string mode)
    {
        if (mode == _mode || !_modes.Contains(mode) || _editor == null) return;
        _mode = mode;
        UpdateMenuChecks();

        _idle?.Stop();
        _programStrip?.Pause();
        if (_host != null)
        {
            _root.Children.Remove(_host);
            _host.Dispose();
            _host = null;
        }
        _node.ReleaseEditor(_editor);
        _editor = null;

        var editor = _node.CreateEditor();
        if (editor == null)
        {
            Close(); // 作り直せなかった。窓だけが残らないよう閉じる
            return;
        }
        _editor = editor;
        AttachEditor();
        SizeToContent = SizeToContent.WidthAndHeight; // 利用者が窓の縁を動かしたあとでも、新しい大きさに合わせる
        _idle?.Start();
        UpdateProgramStripPolling();
        ScaleModeChanged?.Invoke(this, _mode);
    }

    void AddScaleMenu()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        var menu = GetSystemMenu(hwnd, false);
        if (menu == IntPtr.Zero) return;
        _systemMenu = menu;

        _scaleMenu = CreatePopupMenu();
        for (int i = 0; i < _modes.Count; i++)
            AppendMenu(_scaleMenu, MF_STRING, (UIntPtr)(uint)(MenuIdBase + i * MenuIdStep), EditorScale.Label(_modes[i], _node.CanSendEditorScale));
        AppendMenu(menu, MF_SEPARATOR, UIntPtr.Zero, null);
        AppendMenu(menu, MF_POPUP | MF_STRING, (UIntPtr)(nuint)_scaleMenu, Strings.EditorMenu_Scale);
        // 選択欄を作れるプラグインだけ (マルチティンバーの音色などは、出しても意味がないので項目ごと出さない)
        if (_programStrip != null)
            AppendMenu(menu, MF_STRING | (ProgramStripVisible ? MF_CHECKED : MF_UNCHECKED), (UIntPtr)(uint)MenuIdProgramStrip, Strings.EditorMenu_ShowProgramStrip);
        UpdateMenuChecks();
    }

    void UpdateMenuChecks()
    {
        if (_scaleMenu == IntPtr.Zero) return;
        var index = Math.Max(0, _modes.IndexOf(_mode));
        CheckMenuRadioItem(_scaleMenu, (uint)MenuIdBase, (uint)(MenuIdBase + (_modes.Count - 1) * MenuIdStep),
            (uint)(MenuIdBase + index * MenuIdStep), MF_BYCOMMAND);
    }

    IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        switch (msg)
        {
            case WM_ENTERSIZEMOVE:
                _size.SetSizeMoving(true);
                return IntPtr.Zero;
            case WM_EXITSIZEMOVE:
                _size.SetSizeMoving(false);
                return IntPtr.Zero;
            case WM_SIZING:
                // 縁のドラッグ (移動では来ない)。WPF も SizeToContent を Manual にする
                BeginUserSizing();
                return IntPtr.Zero;
        }
        if (msg == WM_SYSCOMMAND)
        {
            var command = (int)(wParam.ToInt64() & 0xFFF0);
            if (command == MenuIdProgramStrip && _programStrip != null)
            {
                handled = true;
                Dispatcher.BeginInvoke(() => SetProgramStripVisible(!ProgramStripVisible));
                return IntPtr.Zero;
            }
            var offset = command - MenuIdBase;
            if (offset >= 0 && offset % MenuIdStep == 0 && offset / MenuIdStep < _modes.Count)
            {
                handled = true;
                var mode = _modes[offset / MenuIdStep];
                // メニューの処理が終わってから、エディタを作り直す
                Dispatcher.BeginInvoke(() => ChangeMode(mode));
            }
        }
        return IntPtr.Zero;
    }

    // ---- プログラムの選択欄 ----

    void BuildProgramStrip()
    {
        _programStrip = PluginProgramStrip.Create(_node, _showProgramsChoice);
        if (_programStrip != null) _root.Children.Add(_programStrip);
    }

    void UpdateProgramStripPolling()
    {
        if (!_closed && _host != null && IsVisible && WindowState != WindowState.Minimized && ProgramStripVisible)
            _programStrip?.Resume();
        else
            _programStrip?.Pause();
    }

    /// <summary>メニューで選択欄を出し入れする。窓の大きさを合わせ直し、選んだ値を知らせる (プラグインごとに覚えるため)。</summary>
    void SetProgramStripVisible(bool visible)
    {
        if (_programStrip == null || visible == ProgramStripVisible) return;
        _programStrip.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        if (_systemMenu != IntPtr.Zero)
            CheckMenuItem(_systemMenu, (uint)MenuIdProgramStrip, MF_BYCOMMAND | (visible ? MF_CHECKED : MF_UNCHECKED));
        UpdateProgramStripPolling();
        SizeToContent = SizeToContent.WidthAndHeight;
        ProgramStripChanged?.Invoke(this, visible);
    }

    [DllImport("user32.dll")]
    static extern IntPtr GetSystemMenu(IntPtr hwnd, bool revert);

    [DllImport("user32.dll")]
    static extern IntPtr CreatePopupMenu();

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool AppendMenu(IntPtr menu, uint flags, UIntPtr newItem, string? text);

    [DllImport("user32.dll")]
    static extern uint CheckMenuItem(IntPtr menu, uint item, uint check);

    [DllImport("user32.dll")]
    static extern bool CheckMenuRadioItem(IntPtr menu, uint first, uint last, uint check, uint flags);

    [DllImport("user32.dll")]
    static extern int SetThreadDpiHostingBehavior(int value);}
