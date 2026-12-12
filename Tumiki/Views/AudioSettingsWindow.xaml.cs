// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Windows;

namespace Tumiki.Views;

public partial class AudioSettingsWindow : Window
{
    public AudioSettingsWindow() => InitializeComponent();

    void OnOk(object sender, RoutedEventArgs e) => DialogResult = true;
}
