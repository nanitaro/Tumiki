// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Tumiki.Plugins;
using Tumiki.ViewModels;

namespace Tumiki.Views;

/// <summary>汎用エディタの窓。開いている間、プラグインの値を定期的に読み直す。</summary>
public partial class GenericEditorWindow : Window
{
    readonly GenericEditorViewModel _viewModel;
    readonly DispatcherTimer _timer;
    bool _closed;

    // 一覧の初期の高さで、ちょうど見せる行の上限 (それより多いときはスクロール)
    const int InitialVisibleRows = 5;

    // 手で書き換えたファイルで、極端に小さい窓にしないための下限
    const double MinSavedHeight = 100;

    /// <summary>利用者が窓の大きさを変えた (枠のドラッグを終えたとき)。プロジェクトに覚えてもらう。</summary>
    public event EventHandler<Size>? UserResized;

    /// <param name="saved">プロジェクトに覚えている大きさ。null なら、パラメータの数に合わせた高さで開く。</param>
    public GenericEditorWindow(IPluginNode node, Size? saved = null)
    {
        InitializeComponent();
        _viewModel = new GenericEditorViewModel(node);
        DataContext = _viewModel;

        if (saved is { } size)
        {
            // 表示する前に入れておけば、CenterOwner がこの大きさで真ん中に置く
            Width = Math.Max(size.Width, MinWidth);
            Height = Math.Max(size.Height, MinSavedHeight);
            MinHeight = Math.Min(MinHeight, Height); // 1 行に合わせた低い窓を覚えていても、引き伸ばさない
        }
        else
        {
            Loaded += (_, _) => FitHeightToParameters();
        }
        SourceInitialized += (_, _) => HwndSource.FromHwnd(new WindowInteropHelper(this).Handle)?.AddHook(WatchResizeEnd);

        // プラグイン側の変化を映すため、表示中だけ 0.25 秒ごとに読み直す。
        _timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(250) };
        _timer.Tick += (_, _) =>
        {
            if (CanPoll) _viewModel.Update();
            else _timer.Stop();
        };
        Loaded += (_, _) => UpdatePolling();
        IsVisibleChanged += (_, _) => UpdatePolling();
        StateChanged += (_, _) => UpdatePolling();
        Closed += (_, _) => { _closed = true; _timer.Stop(); };
    }

    bool CanPoll => !_closed && IsVisible && WindowState != WindowState.Minimized;

    void UpdatePolling()
    {
        if (!CanPoll) { _timer.Stop(); return; }
        if (_timer.IsEnabled) return;
        _viewModel.Update(); // 再表示時は、休止中の変更をすぐに読み直す。
        _timer.Start();
    }

    public IPluginNode Node => _viewModel.Node;

    /// <summary>
    /// 一覧の高さを、パラメータが 1〜4 個ならその数、5 個以上なら 5 個がちょうど見える高さにする
    /// (固定の高さだと、1 個しかないプラグインでも下が空白になった)。行の高さはテーマや DPI で変わるので、並んだ行を測る。
    /// </summary>
    void FitHeightToParameters()
    {
        var scroller = FindDescendant<ScrollViewer>(_list);
        if (scroller == null) return;
        var rows = Math.Min(_list.Items.Count, InitialVisibleRows);
        double rowHeight = 0;
        if (rows > 0)
        {
            if (_list.ItemContainerGenerator.ContainerFromIndex(0) is not ListBoxItem first || first.ActualHeight <= 0) return; // 測れない。元の高さのまま
            rowHeight = first.ActualHeight;
        }

        // 一覧の見えている高さとの差だけ、窓を伸び縮みさせる (上の選択欄・絞り込み欄・タイトルバーなどは、そのまま残る)
        var delta = rowHeight * rows - scroller.ActualHeight;
        var height = Math.Max(ActualHeight + delta, MinSavedHeight);
        MinHeight = Math.Min(MinHeight, height);
        Top += (ActualHeight - height) / 2; // CenterOwner は元の高さで真ん中に置いたので、置き直す
        Height = height;
    }

    static T? FindDescendant<T>(DependencyObject parent) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T found) return found;
            if (FindDescendant<T>(child) is { } deeper) return deeper;
        }
        return null;
    }

    // 枠のドラッグを終えたときだけ知らせる (ドラッグの途中や、初期の高さの調整、最大化では知らせない)
    IntPtr WatchResizeEnd(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        const int WM_EXITSIZEMOVE = 0x0232;
        if (msg == WM_EXITSIZEMOVE && WindowState == WindowState.Normal)
            UserResized?.Invoke(this, new Size(ActualWidth, ActualHeight)); // 動かしただけで大きさが同じなら、受け手が無視する
        return IntPtr.Zero;
    }
}
