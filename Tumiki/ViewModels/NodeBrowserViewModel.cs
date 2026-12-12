// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Tumiki.Audio.Nodes;
using Tumiki.Plugins;
using Tumiki.Resources;

namespace Tumiki.ViewModels;

/// <summary>ノード一覧の項目 1 つ (お気に入りを、その場で変えられる)。</summary>
public sealed partial class NodeItem : ObservableObject
{
    readonly NodeMetaStore _meta;
    readonly Action _changed;
    bool _isFavorite;

    public NodeItem(NodeTypeInfo info, NodeMetaStore meta, Action changed)
    {
        Info = info;
        _meta = meta;
        _changed = changed;
        _isFavorite = meta.IsFavorite(info.TypeId);
    }

    public NodeTypeInfo Info { get; }

    public string Name => Info.DisplayName;

    public string Category => Info.Category;

    public bool IsFavorite
    {
        get => _isFavorite;
        set
        {
            if (_isFavorite == value) return;
            _isFavorite = value;
            _meta.SetFavorite(Info.TypeId, value);
            OnPropertyChanged();
            _changed();
        }
    }

    [RelayCommand]
    void ToggleFavorite() => IsFavorite = !IsFavorite;
}

/// <summary>ノードの一覧 (分類の絞り込み・お気に入り・最近使った順)。プラグインの一覧 (<see cref="PluginBrowserViewModel"/>) と同じ使い勝手にする。</summary>
public sealed partial class NodeBrowserViewModel : ObservableObject
{
    readonly IReadOnlyList<NodeTypeInfo> _types;
    readonly NodeMetaStore _meta;
    readonly Action<NodeTypeInfo> _addRequested;
    readonly Dictionary<NodeTypeInfo, NodeItem> _items = [];

    public NodeBrowserViewModel(IReadOnlyList<NodeTypeInfo> types, NodeMetaStore meta, Action<NodeTypeInfo> addRequested)
    {
        _types = types;
        _meta = meta;
        _addRequested = addRequested;
        foreach (var type in types) _items[type] = new NodeItem(type, meta, OnItemChanged);
        ViewFilters =
        [
            new ApiItem<LibraryView>(LibraryView.All, Strings.Library_ViewAll),
            new ApiItem<LibraryView>(LibraryView.Favorites, Strings.Library_ViewFavorites),
            new ApiItem<LibraryView>(LibraryView.Recent, Strings.Library_ViewRecent),
        ];
        // 狭い欄に収まるよう、「絞り込まない」の項目は、短い名前にする
        CategoryFilters = [new ApiItem<string?>(null, Strings.Library_CategoryAll), .. NodeFilter.Categories(types).Select(c => new ApiItem<string?>(c, c))];
        SelectedViewFilter = ViewFilters[0];
        SelectedCategoryFilter = CategoryFilters[0];
        ApplyFilter();
    }

    public IReadOnlyList<ApiItem<LibraryView>> ViewFilters { get; }

    public IReadOnlyList<ApiItem<string?>> CategoryFilters { get; }

    public ObservableCollection<NodeItem> Nodes { get; } = [];

    [ObservableProperty]
    public partial string SearchText { get; set; } = "";

    [ObservableProperty]
    public partial ApiItem<LibraryView> SelectedViewFilter { get; set; }

    [ObservableProperty]
    public partial ApiItem<string?> SelectedCategoryFilter { get; set; }

    [ObservableProperty]
    public partial NodeItem? SelectedNode { get; set; }

    [ObservableProperty]
    public partial string Status { get; set; } = "";

    partial void OnSearchTextChanged(string value) => ApplyFilter();

    partial void OnSelectedViewFilterChanged(ApiItem<LibraryView> value) => ApplyFilter();

    partial void OnSelectedCategoryFilterChanged(ApiItem<string?> value) => ApplyFilter();

    /// <summary>お気に入りが変わった: 「すべて」以外の表示のときだけ、一覧を作り直す (作り直すと、スクロールの位置が戻るため)。</summary>
    void OnItemChanged()
    {
        if (SelectedViewFilter.Api != LibraryView.All || SearchText.Trim().Length > 0) ApplyFilter();
    }

    void ApplyFilter()
    {
        var matched = NodeFilter.Apply(_types, SelectedCategoryFilter?.Api, SelectedViewFilter?.Api ?? LibraryView.All, _meta, SearchText);
        var selected = SelectedNode;
        Nodes.Clear();
        foreach (var type in matched) Nodes.Add(_items[type]);
        SelectedNode = selected != null && Nodes.Contains(selected) ? selected : null;
        Status = SelectedViewFilter?.Api switch
        {
            LibraryView.Favorites when Nodes.Count == 0 => Strings.Library_NoFavoriteNodes,
            LibraryView.Recent when Nodes.Count == 0 && SearchText.Trim().Length == 0 => Strings.Library_NoRecentNodes,
            _ => string.Format(Strings.Library_Count, Nodes.Count, _types.Count),
        };
    }

    /// <summary>グラフに足した (最近使った順が変わった) あとに呼ぶ。「最近使った」の表示のときは、一覧を作り直す。</summary>
    public void RefreshAfterUse()
    {
        if (SelectedViewFilter.Api == LibraryView.Recent) ApplyFilter();
    }

    [RelayCommand]
    void Add(NodeItem? item)
    {
        var type = (item ?? SelectedNode)?.Info;
        if (type != null) _addRequested(type);
    }
}
