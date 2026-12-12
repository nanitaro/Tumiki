// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using Tumiki.Plugins;

namespace Tumiki.Views;

/// <summary>読み込まないプラグイン (読み込み中に落ちたもの) の一覧と、解除。</summary>
public partial class BlockedPluginsWindow : Window
{
    readonly PluginBlockStore _store;
    readonly ObservableCollection<BlockedPlugin> _items;

    public BlockedPluginsWindow(PluginBlockStore store)
    {
        InitializeComponent();
        _store = store;
        _items = new ObservableCollection<BlockedPlugin>(store.All);
        _list.ItemsSource = _items;
        ShowEmpty();
    }

    /// <summary>この窓で解除したプラグインのキー。呼び出し側が、グラフの中のノードを読み込み直す。</summary>
    public List<string> Unblocked { get; } = [];

    void ShowEmpty() => _empty.Visibility = _items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

    void OnUnblock(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string key }) return;
        if (_store.Unblock(key)) Unblocked.Add(key);
        var item = _items.FirstOrDefault(b => b.Key == key);
        if (item != null) _items.Remove(item);
        ShowEmpty();
    }

    void OnClose(object sender, RoutedEventArgs e) => Close();
}
