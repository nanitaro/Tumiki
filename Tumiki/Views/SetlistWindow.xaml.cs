// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Tumiki.ViewModels;

namespace Tumiki.Views;

/// <summary>セットリストの窓。別のモニターに置いて、ライブ中にパッチを送るための、独立した窓 (非モーダル)。</summary>
public partial class SetlistWindow : Window
{
    static readonly string s_placementPath = Path.Combine(AppContext.BaseDirectory, "UserData", "setlist-window.json");

    readonly SetlistViewModel _viewModel;

    public SetlistWindow(MainViewModel main)
    {
        InitializeComponent();
        _viewModel = new SetlistViewModel(main);
        DataContext = _viewModel;
        RestorePlacement();
        // 今のパッチが変わったとき (次へ / 前へ、MIDI、OSC、並べ替えなど) と、窓を開いたとき、その行が見える位置へスクロールする
        _viewModel.CurrentChanged += (_, index) => ScrollToCurrentSoon(index);
        Loaded += (_, _) => ScrollToCurrentSoon(_viewModel.CurrentIndex);
        Closing += (_, _) => SavePlacement();
        Closed += (_, _) => _viewModel.Dispose();
    }

    void OnActivated(object? sender, EventArgs e) => _viewModel.RefreshSettings();

    /// <summary>
    /// 一覧は、切り替えのたびに項目を作り直すので、行の部品ができて、並びが終わってから動かす (すぐだと、部品がまだない / 位置が古い)。
    /// </summary>
    void ScrollToCurrentSoon(int index)
    {
        if (index < 0) return;
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () => EnsureVisible(index));
    }

    /// <summary>
    /// 現在の行と、その前後 1 行 (先頭・末尾では、ある側だけ) が、一覧の枠にすべて入るように、スクロールする。
    /// - すべて入っていれば、動かさない (行をクリックしたとき、見えている間の「次へ」で、一覧が動かないように)。
    /// - 遠くへ飛んだとき (現在の行が見えていない。窓を開いた、番号キー、番号指定など) や、枠が低くて 3 行が入らないときは、現在の行を枠の中央に置く。
    /// - 現在の行は見えていて、前後の 1 行が切れているだけ (「次へ / 前へ」で 1 つずつ進んだとき) は、切れている分だけ動かす
    ///   (1 回ごとに 1 行分ずつ動いて、前後の行が常に見える。中央に置き直すと、数回おきに大きく跳ぶため)。
    /// </summary>
    void EnsureVisible(int index)
    {
        var host = FindItemsControl(_scroll);
        if (host == null) return;
        FrameworkElement? Row(int i) => i >= 0 && i < host.Items.Count ? host.ItemContainerGenerator.ContainerFromIndex(i) as FrameworkElement : null;
        if (Row(index) is not { IsLoaded: true } current) return;
        var first = Row(index - 1) ?? current;
        var last = Row(index + 1) ?? current;
        if (!first.IsLoaded || !last.IsLoaded) return;

        double Top(FrameworkElement e) => e.TransformToAncestor(_scroll).Transform(new Point(0, 0)).Y;   // 枠の上端からの位置
        var viewport = _scroll.ViewportHeight;
        var rangeTop = Top(first);
        var rangeBottom = Top(last) + last.ActualHeight;
        if (rangeTop >= 0 && rangeBottom <= viewport) return;

        var currentTop = Top(current);
        var currentVisible = currentTop >= 0 && currentTop + current.ActualHeight <= viewport;
        if (!currentVisible || rangeBottom - rangeTop > viewport)
        {
            _scroll.ScrollToVerticalOffset(_scroll.VerticalOffset + currentTop - (viewport - current.ActualHeight) / 2);
            return;
        }
        // 上が切れていれば、その分だけ上へ (負の値)、下が切れていれば、その分だけ下へ。3 行が入る高さなので、両方は切れない
        _scroll.ScrollToVerticalOffset(_scroll.VerticalOffset + (rangeTop < 0 ? rangeTop : rangeBottom - viewport));
    }

    static ItemsControl? FindItemsControl(DependencyObject root) => root is ItemsControl items ? items : (root as ContentControl)?.Content as ItemsControl;

    /// <summary>
    /// 前 / 次 / 番号のキー。メモ欄などの、文字を入れる欄にフォーカスがあるときは、効かせない (入力を邪魔しない)。
    /// ロック中は、ビューモデルの側が何もしない。
    /// </summary>
    void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (Keyboard.FocusedElement is TextBox) return;
        switch (e.Key)
        {
            case Key.Left or Key.PageUp:
                if (_viewModel.PreviousCommand.CanExecute(null)) _viewModel.PreviousCommand.Execute(null);
                e.Handled = true;
                break;
            case Key.Right or Key.PageDown:
                if (_viewModel.NextCommand.CanExecute(null)) _viewModel.NextCommand.Execute(null);
                e.Handled = true;
                break;
            case >= Key.D1 and <= Key.D9:
                _viewModel.GoToNumber(e.Key - Key.D1 + 1);
                e.Handled = true;
                break;
            case >= Key.NumPad1 and <= Key.NumPad9:
                _viewModel.GoToNumber(e.Key - Key.NumPad1 + 1);
                e.Handled = true;
                break;
        }
    }

    // 位置と大きさ (別のモニターに置いたままにできる)。モニターが減って、画面の外になったときは、既定の位置に戻す
    void RestorePlacement()
    {
        if (WindowPlacementStore.Restore(this, s_placementPath) is { } placement)
            _viewModel.AlwaysOnTop = placement.AlwaysOnTop ?? false;
    }

    void SavePlacement()
    {
        if (WindowState != WindowState.Normal) return;
        WindowPlacementStore.Save(s_placementPath, new Rect(Left, Top, Width, Height), _viewModel.AlwaysOnTop);
    }
}
