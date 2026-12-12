// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Collections.ObjectModel;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Tumiki.Core.Graph;
using Tumiki.Plugins;
using Tumiki.Resources;

namespace Tumiki.ViewModels;

/// <summary>検索して追加する欄の候補・選択・接続元を管理する。実際のグラフ編集は呼び出し側へ渡す。</summary>
public sealed partial class QuickAddViewModel(
    Func<IReadOnlyList<QuickAddItem>> buildItems,
    Func<IReadOnlyList<QuickAddItem>, PortInfo, IReadOnlyList<QuickAddItem>> filter,
    Action<QuickAddItem, ConnectorViewModel?> add) : ObservableObject
{
    IReadOnlyList<QuickAddItem> _items = [];
    ConnectorViewModel? _source;

    public Point? DropPosition { get; private set; }

    [ObservableProperty]
    public partial string Hint { get; set; } = "";

    [ObservableProperty]
    public partial bool IsOpen { get; set; }

    [ObservableProperty]
    public partial string SearchText { get; set; } = "";

    [ObservableProperty]
    public partial QuickAddItem? SelectedItem { get; set; }

    public ObservableCollection<QuickAddItem> Results { get; } = [];

    partial void OnSearchTextChanged(string value) => Search();

    partial void OnIsOpenChanged(bool value)
    {
        if (value) return;
        _source = null;
        Hint = "";
    }

    public void OpenForConnection(ConnectorViewModel source, Point? position)
    {
        _source = source;
        DropPosition = position;
        _items = filter(buildItems(), source.Port);
        var kind = source.Port.Kind == PortKind.Audio ? Strings.QuickAdd_PortAudio : Strings.QuickAdd_PortMidi;
        Hint = string.Format(Strings.QuickAdd_ConnectHint, source.Node.Title, source.Port.Name, kind);
        SearchText = "";
        Search();
        IsOpen = true;
    }

    [RelayCommand]
    void Open()
    {
        if (IsOpen)
        {
            Close();
            return;
        }
        _source = null;
        Hint = "";
        // スキャンやお気に入りの変更を、開くたびに反映する。
        _items = buildItems();
        SearchText = "";
        Search();
        IsOpen = true;
    }

    [RelayCommand]
    void Close() => IsOpen = false;

    void Search()
    {
        var results = QuickAddSearch.Search(_items, SearchText);
        Results.Clear();
        foreach (var item in results) Results.Add(item);
        SelectedItem = Results.FirstOrDefault();
    }

    public void Move(int delta)
    {
        if (Results.Count == 0) return;
        var index = SelectedItem == null ? -1 : Results.IndexOf(SelectedItem);
        SelectedItem = Results[Math.Clamp(index + delta, 0, Results.Count - 1)];
    }

    [RelayCommand]
    void Commit()
    {
        var item = SelectedItem;
        if (item == null) return;
        var source = _source; // 閉じると消えるため、追加に渡す接続元を先に取る。
        IsOpen = false;
        add(item, source);
    }
}
