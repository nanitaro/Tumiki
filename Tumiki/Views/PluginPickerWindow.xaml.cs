// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Tumiki.Core.Plugins;
using Tumiki.Plugins;
using Tumiki.Resources;

namespace Tumiki.Views;

/// <summary>差し替え先のプラグインを、検索して選ぶ窓。</summary>
public partial class PluginPickerWindow : Window
{
    readonly IReadOnlyList<QuickAddItem> _items;

    public PluginPickerWindow(IReadOnlyList<QuickAddItem> items, string nodeName)
    {
        InitializeComponent();
        _items = items;
        _message.Text = string.Format(Strings.PluginPicker_Message, nodeName);
        Refresh();
        Loaded += (_, _) => _search.Focus();
    }

    /// <summary>選んだプラグイン。選ばずに閉じたら null。</summary>
    public PluginInfo? Selected { get; private set; }

    void Refresh()
    {
        _list.ItemsSource = QuickAddSearch.Search(_items, _search.Text);
        if (_list.Items.Count > 0) _list.SelectedIndex = 0;
    }

    void OnSearchChanged(object sender, TextChangedEventArgs e) => Refresh();

    void OnSelectionChanged(object sender, SelectionChangedEventArgs e) => _ok.IsEnabled = _list.SelectedItem is QuickAddItem { Plugin: not null };

    void OnSearchKeyDown(object sender, KeyEventArgs e)
    {
        // 検索欄から離れずに、上下で選べるようにする
        var delta = e.Key switch { Key.Down => 1, Key.Up => -1, Key.PageDown => 8, Key.PageUp => -8, _ => 0 };
        if (delta == 0 || _list.Items.Count == 0) return;
        _list.SelectedIndex = Math.Clamp(_list.SelectedIndex + delta, 0, _list.Items.Count - 1);
        _list.ScrollIntoView(_list.SelectedItem);
        e.Handled = true;
    }

    void OnDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject source && ItemsControl.ContainerFromElement(_list, source) is ListBoxItem) OnOk(sender, e);
    }

    void OnOk(object sender, RoutedEventArgs e)
    {
        if (_list.SelectedItem is not QuickAddItem { Plugin: { } plugin }) return;
        Selected = plugin;
        DialogResult = true;
    }

    /// <summary>窓を出して、選んだプラグインを返す (キャンセルなら null)。候補は、プラグインだけ。</summary>
    public static PluginInfo? Ask(IReadOnlyList<PluginInfo> plugins, PluginMetaStore meta, string nodeName)
    {
        var items = QuickAddSearch.BuildItems([], plugins, meta);
        var window = new PluginPickerWindow(items, nodeName) { Owner = Application.Current.MainWindow };
        return window.ShowDialog() == true ? window.Selected : null;
    }
}
