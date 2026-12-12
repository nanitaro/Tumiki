// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Windows;

namespace Tumiki.Views;

/// <summary>1 行の文字を入れてもらう小さな窓 (タグ、プリセットの名前など)。</summary>
public partial class TextPromptWindow : Window
{
    public TextPromptWindow(string title, string message, string initial)
    {
        InitializeComponent();
        Title = title;
        _message.Text = message;
        _input.Text = initial;
        Loaded += (_, _) =>
        {
            _input.Focus();
            _input.SelectAll();
        };
    }

    public string Value => _input.Text;

    void OnOk(object sender, RoutedEventArgs e) => DialogResult = true;

    /// <summary>窓を出して、入れた文字を返す。キャンセルなら null。</summary>
    public static string? Ask(string title, string message, string initial = "")
    {
        var window = new TextPromptWindow(title, message, initial) { Owner = Application.Current.MainWindow };
        return window.ShowDialog() == true ? window.Value : null;
    }
}
