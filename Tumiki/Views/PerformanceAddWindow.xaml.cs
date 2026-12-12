// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Windows;
using Tumiki.Audio.Session;
using Tumiki.Core.Project;
using Tumiki.ViewModels;

namespace Tumiki.Views;

/// <summary>パフォーマンス画面に、区画を足すダイアログ。</summary>
public partial class PerformanceAddWindow : Window
{
    readonly PerformanceAddViewModel _viewModel;

    public PerformanceAddWindow(GraphSession session)
    {
        InitializeComponent();
        _viewModel = new PerformanceAddViewModel(session);
        DataContext = _viewModel;
    }

    /// <summary>選んだ内容から作った区画 (キャンセルなら null)。</summary>
    public PerformanceTile? Result { get; private set; }

    void OnAdd(object sender, RoutedEventArgs e)
    {
        Result = _viewModel.ToTile();
        DialogResult = Result != null;
    }
}
