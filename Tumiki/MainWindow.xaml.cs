// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Tumiki.ViewModels;
using Tumiki.Resources;

namespace Tumiki;

public partial class MainWindow : Window
{
    readonly MainViewModel _viewModel = new();

    // 付け替えドラッグの状態
    ConnectionViewModel? _reconnectConn;
    ConnectorViewModel? _hoveredConnector;
    FrameworkElement? _hoveredConnectorElement;
    const double ReconnectHitRadius = 20.0;

    public MainWindow()
    {
        InitializeComponent();
        DataContext = _viewModel;
        // ポートから空きへドラッグして離した場所に、新しいノードを置く
        _viewModel.DropPositionProvider = () => DiagramPos(Mouse.GetPosition(_editor));
        // 保存していない変更があれば、閉じる前に尋ねる (キャンセルなら閉じない)
        Closing += (_, e) => e.Cancel = !_viewModel.ConfirmDiscardChanges();
        Closed += (_, _) => _viewModel.Dispose();

        // Nodify が内部で Handled=true にしたイベントも含めて受け取れるよう、Loaded 後に登録する
        Loaded += (_, _) =>
        {
            _editor.AddHandler(UIElement.PreviewMouseLeftButtonDownEvent,
                new MouseButtonEventHandler(Editor_PreviewMouseDown), handledEventsToo: true);
            _editor.MouseMove += Editor_MouseMove;
            _editor.MouseLeave += (_, _) => { if (_reconnectConn == null) Mouse.OverrideCursor = null; };
        };

        // 検索して追加する欄を開いたら、文字の入力欄に移る。閉じたら、キャンバスに戻す (Ctrl+C などが、すぐ効くように)
        _viewModel.QuickAdd.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName != nameof(QuickAddViewModel.IsOpen)) return;
            Dispatcher.BeginInvoke(() =>
            {
                if (_viewModel.QuickAdd.IsOpen)
                {
                    _quickAddBox.Focus();
                    _quickAddBox.SelectAll();
                }
                else
                {
                    _editor.Focus();
                }
            }, System.Windows.Threading.DispatcherPriority.Input);
        };

        // 前回正常に終了しなかった跡があれば復元を尋ね、そうでなければ、引数で渡されたプロジェクトファイルを開く
        var args = Environment.GetCommandLineArgs();
        var path = args.Length > 1 && System.IO.File.Exists(args[1]) ? args[1] : null;
        Loaded += (_, _) => _viewModel.RecoverOrOpen(path);
    }

    private void OnManualClick(object sender, RoutedEventArgs e)
    {
        var path = Tumiki.Core.Localization.UiLanguage.LocalizedDocument(
            System.IO.Path.Combine(AppContext.BaseDirectory, "manual", "index.html"), System.Globalization.CultureInfo.CurrentUICulture);
        try
        {
            if (!System.IO.File.Exists(path))
            {
                MessageBox.Show(this, Strings.Manual_NotFound,
                    Strings.Manual_Title, MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or System.IO.IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(this, string.Format(Strings.Manual_OpenFailed, ex.Message),
                Strings.Manual_Title, MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void OnVersionClick(object sender, RoutedEventArgs e)
        => new Views.VersionWindow { Owner = this }.ShowDialog();

    // ---- 検索して追加する欄 ----

    /// <summary>上下で選び、Enter で追加、Esc で閉じる。文字の入力欄が、キーを受け取ったまま操作できるようにする。</summary>
    private void OnQuickAddKeyDown(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Down:
                _viewModel.QuickAdd.Move(1);
                _quickAddList.ScrollIntoView(_viewModel.QuickAdd.SelectedItem);
                break;
            case Key.Up:
                _viewModel.QuickAdd.Move(-1);
                _quickAddList.ScrollIntoView(_viewModel.QuickAdd.SelectedItem);
                break;
            case Key.PageDown:
                _viewModel.QuickAdd.Move(8);
                _quickAddList.ScrollIntoView(_viewModel.QuickAdd.SelectedItem);
                break;
            case Key.PageUp:
                _viewModel.QuickAdd.Move(-8);
                _quickAddList.ScrollIntoView(_viewModel.QuickAdd.SelectedItem);
                break;
            case Key.Enter:
                _viewModel.QuickAdd.CommitCommand.Execute(null);
                break;
            case Key.Escape:
                _viewModel.QuickAdd.CloseCommand.Execute(null);
                break;
            default:
                return;
        }
        e.Handled = true;
    }

    /// <summary>外側 (暗い部分) をクリックしたら閉じる。</summary>
    private void OnQuickAddBackdropClick(object sender, MouseButtonEventArgs e)
    {
        _viewModel.QuickAdd.CloseCommand.Execute(null);
        e.Handled = true;
    }

    /// <summary>欄の中のクリックは、外側に伝えない (閉じないように)。</summary>
    private void OnQuickAddPanelClick(object sender, MouseButtonEventArgs e) => e.Handled = true;

    private void OnQuickAddDoubleClick(object sender, MouseButtonEventArgs e)
    {
        // 候補の上でのダブルクリックだけ (余白や、スクロールバーでは、追加しない)
        if (e.OriginalSource is DependencyObject source && ItemsControl.ContainerFromElement(_quickAddList, source) is ListBoxItem)
            _viewModel.QuickAdd.CommitCommand.Execute(null);
    }

    private void Editor_PreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (_reconnectConn != null) return;
        var conn = FindNearestConnectionTarget(DiagramPos(e.GetPosition(_editor)));
        if (conn == null) return;

        _reconnectConn = conn;
        _hoveredConnector = null;
        _hoveredConnectorElement = null;
        _editor.CaptureMouse();
        _editor.MouseLeftButtonUp += Editor_MouseUp;
        _editor.LostMouseCapture += Editor_LostCapture;
        _viewModel.BeginReconnectTarget(conn);
        Mouse.OverrideCursor = Cursors.SizeAll;
        e.Handled = true;
    }

    private void Editor_MouseMove(object sender, MouseEventArgs e)
    {
        var editorPos = e.GetPosition(_editor);
        var diagramPos = DiagramPos(editorPos);
        if (_reconnectConn != null)
        {
            _viewModel.UpdateReconnectDragPoint(diagramPos);
            var (newConnector, newElement) = FindConnectorAndElementAt(editorPos);
            if (newConnector != _hoveredConnector)
            {
                if (_hoveredConnectorElement != null)
                    _hoveredConnectorElement.SetValue(Nodify.PendingConnection.IsOverElementProperty, false);
                _hoveredConnector = newConnector;
                _hoveredConnectorElement = newElement;
                if (_hoveredConnectorElement != null)
                    _hoveredConnectorElement.SetValue(Nodify.PendingConnection.IsOverElementProperty, true);
            }
        }
        else
        {
            Mouse.OverrideCursor = FindNearestConnectionTarget(diagramPos) != null ? Cursors.SizeAll : null;
        }
    }

    private void Editor_MouseUp(object sender, MouseButtonEventArgs e) => EndReconnect();
    private void Editor_LostCapture(object sender, MouseEventArgs e) => EndReconnect();

    private void EndReconnect()
    {
        if (_reconnectConn == null) return;
        var target = _hoveredConnector;
        if (_hoveredConnectorElement != null)
        {
            _hoveredConnectorElement.SetValue(Nodify.PendingConnection.IsOverElementProperty, false);
            _hoveredConnectorElement = null;
        }
        _reconnectConn = null;
        _hoveredConnector = null;
        _editor.MouseLeftButtonUp -= Editor_MouseUp;
        _editor.LostMouseCapture -= Editor_LostCapture;
        _editor.ReleaseMouseCapture();
        Mouse.OverrideCursor = null;
        _viewModel.CompleteReconnectTarget(target);
    }

    private Point DiagramPos(Point editorPos) =>
        new(editorPos.X / _editor.ViewportZoom + _editor.ViewportLocation.X,
            editorPos.Y / _editor.ViewportZoom + _editor.ViewportLocation.Y);

    /// <summary>図形座標でヒット半径内にある接続の TARGET 端を持つ ConnectionViewModel を探す。</summary>
    private ConnectionViewModel? FindNearestConnectionTarget(Point diagramPos)
    {
        const double r2 = ReconnectHitRadius * ReconnectHitRadius;
        return _viewModel.Connections.FirstOrDefault(c =>
        {
            var dx = c.Target.Anchor.X - diagramPos.X;
            var dy = c.Target.Anchor.Y - diagramPos.Y;
            return dx * dx + dy * dy <= r2;
        });
    }

    /// <summary>エディタ上の指定座標にある NodeInput/NodeOutput と対応する ConnectorViewModel を探す。</summary>
    private (ConnectorViewModel? vm, FrameworkElement? el) FindConnectorAndElementAt(Point editorPoint)
    {
        ConnectorViewModel? foundVm = null;
        FrameworkElement? foundEl = null;
        VisualTreeHelper.HitTest(
            _editor,
            null,
            result =>
            {
                var el = result.VisualHit as FrameworkElement;
                while (el != null)
                {
                    if (el is Nodify.NodeInput or Nodify.NodeOutput)
                    {
                        foundVm = el.DataContext as ConnectorViewModel;
                        foundEl = foundVm != null ? el : null;
                        return HitTestResultBehavior.Stop;
                    }
                    el = VisualTreeHelper.GetParent(el) as FrameworkElement;
                }
                return HitTestResultBehavior.Continue;
            },
            new PointHitTestParameters(editorPoint));
        return (foundVm, foundEl);
    }
}
