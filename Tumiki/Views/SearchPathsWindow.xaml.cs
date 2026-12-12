// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Windows;

namespace Tumiki.Views;

public partial class SearchPathsWindow : Window
{
    public SearchPathsWindow() => InitializeComponent();

    void OnOk(object sender, RoutedEventArgs e) => DialogResult = true;
}
