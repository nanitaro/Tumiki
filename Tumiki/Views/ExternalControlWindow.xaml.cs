// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.ComponentModel;
using System.Windows;
using System.Windows.Threading;
using Tumiki.ViewModels;

namespace Tumiki.Views;

public partial class ExternalControlWindow : Window
{
    readonly DispatcherTimer _timer;

    public ExternalControlWindow()
    {
        InitializeComponent();
        // OSC の最後のアドレスなどの表示を、開いている間だけ、0.5 秒ごとに直す
        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        _timer.Tick += (_, _) => (DataContext as ExternalControlViewModel)?.RefreshStatus();
        Loaded += (_, _) =>
        {
            _timer.Start();
            _oscCheck.Focus(); // 開いたら、最初の項目から、キーボードで操作できるようにする
        };
    }

    void OnOk(object sender, RoutedEventArgs e) => DialogResult = true;

    void OnClosing(object? sender, CancelEventArgs e)
    {
        _timer.Stop();
        (DataContext as ExternalControlViewModel)?.CancelLearn();
    }
}
