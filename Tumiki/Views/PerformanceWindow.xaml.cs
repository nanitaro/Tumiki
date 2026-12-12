// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Tumiki.ViewModels;
using Tumiki.Resources;

namespace Tumiki.Views;

/// <summary>
/// パフォーマンス画面。選んだメーター・つまみ・エディタだけを、区画として大きく並べる、独立した窓 (非モーダル)。
/// F11 で全画面 (枠なし・最大化)、Esc か F11 で戻す。位置と大きさは、<c>UserData\performance-window.json</c> に覚える。
/// </summary>
public partial class PerformanceWindow : Window
{
    static readonly string s_placementPath = Path.Combine(AppContext.BaseDirectory, "UserData", "performance-window.json");

    readonly MainViewModel _main;
    readonly PerformanceViewModel _viewModel;
    readonly DispatcherTimer _timer;

    // 全画面にする前の窓の状態 (戻すため)
    Rect _restoreBounds;
    bool _fullscreen;

    // 「Windows に拡大させる」(DPI 非対応のプラグイン向け) のエディタを子窓に持てるよう、窓のハンドルを作る前に、スレッドの DPI の扱いを「混在」にする。
    // ハンドルができたら元に戻す (プラグインのエディタ窓と同じやり方)
    const int HostingBehaviorMixed = 1;
    int _previousHosting = -2;

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern int SetThreadDpiHostingBehavior(int value);

    public PerformanceWindow(MainViewModel main)
    {
        try { _previousHosting = SetThreadDpiHostingBehavior(HostingBehaviorMixed); } catch { }
        SourceInitialized += (_, _) =>
        {
            if (_previousHosting == -2) return;
            try { SetThreadDpiHostingBehavior(_previousHosting); } catch { }
            _previousHosting = -2;
        };
        InitializeComponent();
        _main = main;
        _viewModel = new PerformanceViewModel(main);
        DataContext = _viewModel;
        RestorePlacement();

        // メーターの動きに付いて行けるよう 33 ms ごと。最小化・隠れている間は止める
        _timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(33) };
        _timer.Tick += (_, _) =>
        {
            if (WindowState == WindowState.Minimized || !IsVisible) return;
            _viewModel.Tick();
            ClipEditors();
        };
        Loaded += (_, _) =>
        {
            UpdateDpi();
            _timer.Start();
        };
        DpiChanged += (_, _) => UpdateDpi();
        // 通常のエディタ窓を開こうとしたとき、すでにこの窓に埋め込んでいれば、前に出す
        _main.Editors.EmbeddedActivationRequested += OnEmbeddedActivationRequested;
        Closing += (_, _) => SavePlacement();
        Closed += (_, _) =>
        {
            _timer.Stop();
            _main.Editors.EmbeddedActivationRequested -= OnEmbeddedActivationRequested;
            _viewModel.Dispose();   // 埋め込んだエディタを、ノードに返す
        };
    }

    /// <summary>
    /// 埋め込んだプラグインのエディタ (本物の Windows の窓) を、スクロール枠の見える範囲だけに切り取る。
    /// これをしないと、スクロールしたとき、枠の外 (上の状態の帯など) に、エディタがはみ出して描かれる。
    /// </summary>
    void ClipEditors()
    {
        foreach (var host in Descendants<PluginUi.PluginEditorHost>(_scroll))
        {
            if (host.ActualWidth <= 0 || host.ActualHeight <= 0 || !host.IsVisible) continue;
            // 「Windows に拡大させる」のエディタは、96 DPI の世界の窓なので、切り取りの座標も、画面の倍率を掛けない
            var scale = host.IsUnaware ? 1.0 : VisualTreeHelper.GetDpi(host).DpiScaleX;
            // この部品の、スクロール枠の座標での位置と大きさ (スクロールの分も含む)
            var origin = host.TransformToAncestor(_scroll).Transform(new Point(0, 0));
            var bounds = new Rect(origin, new Size(host.ActualWidth, host.ActualHeight));
            var viewport = new Rect(0, 0, _scroll.ViewportWidth, _scroll.ViewportHeight);
            var visible = Rect.Intersect(bounds, viewport);
            // 部品の左上を原点にした範囲にする。見える部分がなければ、空 (全部隠す)
            host.ClipTo(visible.IsEmpty ? Rect.Empty : new Rect(visible.X - origin.X, visible.Y - origin.Y, visible.Width, visible.Height), scale);
        }
    }

    static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match) yield return match;
            foreach (var inner in Descendants<T>(child)) yield return inner;
        }
    }

    void UpdateDpi() => _viewModel.Dpi = (float)VisualTreeHelper.GetDpi(this).DpiScaleX;

    void OnEmbeddedActivationRequested(Guid id)
    {
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
    }

    // ---- 区画の追加 ----

    void OnAddTile(object sender, RoutedEventArgs e)
    {
        var dialog = new PerformanceAddWindow(_main.Session) { Owner = this };
        if (dialog.ShowDialog() == true && dialog.Result is { } tile) _viewModel.AddTile(tile);
    }

    // ---- 区画のドラッグでの入れ替え (編集モードのとき) ----

    Point? _dragStart;
    Border? _dropTarget;

    // 押した見出しの区画を覚える (素早く動かすと、最初に動きを受けるのが別の区画の見出しになるため)
    PerformanceTileViewModel? _dragTile;

    void OnTileDragStart(object sender, MouseButtonEventArgs e)
    {
        _dragStart = e.GetPosition(this);
        _dragTile = (sender as FrameworkElement)?.DataContext as PerformanceTileViewModel;
        // 押している間は、見出しが動きを受け取り続ける (別の区画の上に出ても、ドラッグの元がずれない)
        (sender as UIElement)?.CaptureMouse();
    }

    void OnTileDragMove(object sender, MouseEventArgs e)
    {
        if (_dragStart is not { } start || _dragTile is not { } tile || e.LeftButton != MouseButtonState.Pressed)
        {
            _dragStart = null;
            _dragTile = null;
            return;
        }
        if (!_viewModel.IsEditing) return;
        var now = e.GetPosition(this);
        if (Math.Abs(now.X - start.X) < SystemParameters.MinimumHorizontalDragDistance
            && Math.Abs(now.Y - start.Y) < SystemParameters.MinimumVerticalDragDistance) return;
        _dragStart = null;
        _dragTile = null;
        (sender as UIElement)?.ReleaseMouseCapture();
        BeginGhost(sender as FrameworkElement, tile);
        try
        {
            DragDrop.DoDragDrop((DependencyObject)sender, new DataObject(typeof(PerformanceTileViewModel), tile), DragDropEffects.Move);
        }
        finally
        {
            EndGhost();
            ClearDropHighlight();
        }
    }

    // ---- ドラッグ中の、半透明の見た目 ----
    // つかんでいる区画を、画像にして、半透明の小さな窓に載せ、カーソルに付けて動かす。元の区画は、薄くして、元の場所だけを示す

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    struct NativePoint { public int X, Y; }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern bool GetCursorPos(out NativePoint point);

    const double GhostOpacity = 0.6;
    const double SourceOpacity = 0.4;

    Window? _ghost;
    Border? _ghostSource;

    static Border? FrameOf(DependencyObject? element)
    {
        for (var e = element; e != null; e = VisualTreeHelper.GetParent(e))
            if (e is Border { Name: "Frame" } border) return border;
        return null;
    }

    void BeginGhost(FrameworkElement? header, PerformanceTileViewModel tile)
    {
        EndGhost();
        var frame = FrameOf(header);
        if (frame == null || header == null) return;
        // プラグインのエディタ (本物の Windows の窓) は、画像にすると空になるので、見出しの部分だけを写す
        FrameworkElement target = tile is PerformanceEditorTileViewModel && header.Parent is FrameworkElement headerRow ? headerRow : frame;
        var width = target.ActualWidth;
        var height = target.ActualHeight;
        if (width <= 0 || height <= 0) return;
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
            dc.DrawRectangle(new VisualBrush(target), null, new Rect(0, 0, width, height));
        var dpi = VisualTreeHelper.GetDpi(this);
        var bitmap = new RenderTargetBitmap((int)Math.Ceiling(width * dpi.DpiScaleX), (int)Math.Ceiling(height * dpi.DpiScaleY), 96 * dpi.DpiScaleX, 96 * dpi.DpiScaleY, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        var image = new System.Windows.Controls.Image { Source = bitmap, Width = width, Height = height, Stretch = Stretch.Fill };
        _ghost = new Window
        {
            Title = "drag-ghost",
            WindowStyle = WindowStyle.None,
            AllowsTransparency = true,
            Background = Brushes.Transparent,
            ShowInTaskbar = false,
            ShowActivated = false,
            Topmost = true,
            Focusable = false,
            IsHitTestVisible = false,
            ResizeMode = ResizeMode.NoResize,
            SizeToContent = SizeToContent.WidthAndHeight,
            Owner = this,
            // エディタの区画は、見出しだけなので、区画の背景色を敷く
            Content = new Border { Background = new SolidColorBrush(Color.FromRgb(0x26, 0x26, 0x26)), CornerRadius = new CornerRadius(6), Padding = new Thickness(0), Child = image, Opacity = GhostOpacity, IsHitTestVisible = false },
        };
        MoveGhost();
        _ghost.Show();
        _ghostSource = frame;
        frame.Opacity = SourceOpacity;
    }

    void MoveGhost()
    {
        if (_ghost == null || !GetCursorPos(out var p)) return;
        var dpi = VisualTreeHelper.GetDpi(this);
        // カーソルの、少し右下 (カーソルの真下に置くと、落とし先が見えにくい)
        _ghost.Left = p.X / dpi.DpiScaleX + 12;
        _ghost.Top = p.Y / dpi.DpiScaleY + 12;
    }

    void EndGhost()
    {
        _ghost?.Close();
        _ghost = null;
        // 局所の値を外して、「ノードがない」の灰色など、もとの見た目に戻す
        _ghostSource?.ClearValue(OpacityProperty);
        _ghostSource = null;
    }

    void OnTileGiveFeedback(object sender, GiveFeedbackEventArgs e) => MoveGhost();

    // ---- 題名の右クリックのメニュー (エディタの区画の、表示スケール) ----

    void OnTileRightClick(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement header) return;
        // 表示スケールを選べる区画 (本体の中で動くプラグインのエディタ) だけ。ロックの間は、つまみやボタンと同じく出さない
        if (header.DataContext is not PerformanceEditorTileViewModel { CanChangeScale: true } tile || _viewModel.IsLocked) return;
        e.Handled = true;
        var current = tile.CurrentScaleMode;
        var menu = new ContextMenu();
        menu.Items.Add(new MenuItem { Header = Strings.EditorMenu_Scale, IsEnabled = false });
        menu.Items.Add(new Separator());
        foreach (var choice in tile.ScaleChoices)
        {
            var item = new MenuItem { Header = choice.Label, IsCheckable = true, IsChecked = choice.Mode == current };
            item.Click += (_, _) => tile.SelectScale(choice);
            menu.Items.Add(item);
        }
        menu.PlacementTarget = header;
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.MousePoint;
        menu.IsOpen = true;
    }

    void OnTileDragEnd(object sender, MouseButtonEventArgs e)
    {
        _dragStart = null;
        _dragTile = null;
        (sender as UIElement)?.ReleaseMouseCapture();
    }

    void OnTileDragOver(object sender, DragEventArgs e)
    {
        var allowed = _viewModel.IsEditing && e.Data.GetDataPresent(typeof(PerformanceTileViewModel));
        e.Effects = allowed ? DragDropEffects.Move : DragDropEffects.None;
        e.Handled = true;
        if (!allowed || sender is not Border border) return;
        if (!ReferenceEquals(_dropTarget, border))
        {
            ClearDropHighlight();
            _dropTarget = border;
            border.BorderBrush = new SolidColorBrush(Color.FromRgb(0x4F, 0xC3, 0xF7));   // 落とす先を、青い枠で示す
            border.BorderThickness = new Thickness(3);
        }
        // 長い一覧でも、ドラッグしたまま、端へ寄せると、スクロールする
        var y = e.GetPosition(_scroll).Y;
        if (y < 48) _scroll.ScrollToVerticalOffset(_scroll.VerticalOffset - 24);
        else if (y > _scroll.ViewportHeight - 48) _scroll.ScrollToVerticalOffset(_scroll.VerticalOffset + 24);
    }

    void OnTileDragLeave(object sender, DragEventArgs e)
    {
        if (ReferenceEquals(_dropTarget, sender)) ClearDropHighlight();
    }

    void OnTileDrop(object sender, DragEventArgs e)
    {
        ClearDropHighlight();
        e.Handled = true;
        if (!_viewModel.IsEditing || e.Data.GetData(typeof(PerformanceTileViewModel)) is not PerformanceTileViewModel source) return;
        if ((sender as FrameworkElement)?.DataContext is PerformanceTileViewModel target && !ReferenceEquals(source, target)) _viewModel.DropTile(source, target);
    }

    void ClearDropHighlight()
    {
        if (_dropTarget == null) return;
        _dropTarget.BorderBrush = new SolidColorBrush(Color.FromRgb(0x44, 0x44, 0x44));
        _dropTarget.BorderThickness = new Thickness(1);
        _dropTarget = null;
    }

    // ---- 全画面 ----

    void OnToggleFullscreen(object sender, RoutedEventArgs e) => ToggleFullscreen();

    void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.F11)
        {
            ToggleFullscreen();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape && _fullscreen)
        {
            ToggleFullscreen();
            e.Handled = true;
        }
    }

    void ToggleFullscreen()
    {
        if (!_fullscreen)
        {
            _restoreBounds = WindowState == WindowState.Normal ? new Rect(Left, Top, Width, Height) : RestoreBounds;
            // 最大化のままでは、枠を外す (WindowStyle の変更) が、タスクバーの上まで覆ってしまうことがあるので、いったん元に戻してから
            WindowState = WindowState.Normal;
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            WindowState = WindowState.Maximized;
            _fullscreen = true;
        }
        else
        {
            WindowState = WindowState.Normal;
            WindowStyle = WindowStyle.SingleBorderWindow;
            ResizeMode = ResizeMode.CanResize;
            Left = _restoreBounds.Left;
            Top = _restoreBounds.Top;
            Width = _restoreBounds.Width;
            Height = _restoreBounds.Height;
            _fullscreen = false;
        }
    }

    // ---- 位置と大きさ ----

    void RestorePlacement() => WindowPlacementStore.Restore(this, s_placementPath);

    void SavePlacement()
    {
        // 次に開いたときは、全画面にする前の位置と大きさで始める。
        var bounds = _fullscreen ? _restoreBounds : WindowState == WindowState.Normal ? new Rect(Left, Top, Width, Height) : RestoreBounds;
        if (bounds.Width <= 0 || bounds.Height <= 0) return;
        WindowPlacementStore.Save(s_placementPath, bounds);
    }
}
