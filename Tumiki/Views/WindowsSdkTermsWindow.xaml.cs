// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.IO;
using System.Windows;
using Tumiki.Resources;

namespace Tumiki.Views;

public partial class WindowsSdkTermsWindow : Window
{
    public WindowsSdkTermsWindow()
    {
        InitializeComponent();
        try
        {
            _terms.Text = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "licenses", "Microsoft-Windows-SDK.txt"));
            _agree.IsEnabled = true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _terms.Text = string.Format(Strings.Common_LicenseFileMissing, "Microsoft-Windows-SDK.txt");
        }
    }

    void OnAgreeChanged(object sender, RoutedEventArgs e) => _accept.IsEnabled = _agree.IsChecked == true;

    void OnAccept(object sender, RoutedEventArgs e)
    {
        DialogResult = true;
    }
}
