// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Collections.ObjectModel;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Tumiki.Core.Plugins;
using Tumiki.Plugins;
using Tumiki.Plugins.Scanning;
using Tumiki.Resources;

namespace Tumiki.ViewModels;

/// <summary>プラグイン一覧の項目 1 つ (お気に入りとタグを、その場で変えられる)。</summary>
public sealed partial class PluginItem : ObservableObject
{
    readonly PluginMetaStore _meta;
    readonly Action _changed;
    readonly Func<string, string?> _askTags;
    bool _isFavorite;

    public PluginItem(PluginInfo info, PluginMetaStore meta, Action changed, Func<string, string?> askTags)
    {
        Info = info;
        _meta = meta;
        _changed = changed;
        _askTags = askTags;
        _isFavorite = meta.IsFavorite(info);
    }

    public PluginInfo Info { get; }

    public string Name => Info.Name;

    // 開発元がわからないもの (DLL に会社名のない DirectX プラグインなど) は、その欄を飛ばす
    public string Detail => string.Join(" · ", new[] { Info.Format, Info.Vendor, Info.KindLabel, Info.BitnessLabel }.Where(s => !string.IsNullOrWhiteSpace(s)));

    public bool IsFavorite
    {
        get => _isFavorite;
        set
        {
            if (_isFavorite == value) return;
            _isFavorite = value;
            _meta.SetFavorite(Info, value);
            OnPropertyChanged();
            _changed();
        }
    }

    public string TagsText => PluginMetaStore.FormatTags(_meta.TagsOf(Info));

    public bool HasTags => _meta.TagsOf(Info).Count > 0;

    /// <summary>お気に入りの印とタグを、保存してある値から読み直す (別の場所で変えたとき)。</summary>
    public void Reload()
    {
        _isFavorite = _meta.IsFavorite(Info);
        OnPropertyChanged(nameof(IsFavorite));
        OnPropertyChanged(nameof(TagsText));
        OnPropertyChanged(nameof(HasTags));
    }

    [RelayCommand]
    void ToggleFavorite() => IsFavorite = !IsFavorite;

    [RelayCommand]
    void EditTags()
    {
        var text = _askTags(TagsText);
        if (text == null) return;
        _meta.SetTags(Info, PluginMetaStore.ParseTags(text));
        OnPropertyChanged(nameof(TagsText));
        OnPropertyChanged(nameof(HasTags));
        _changed();
    }
}

/// <summary>プラグインの一覧 (検索・絞り込み・お気に入り・タグ・スキャン)。</summary>
public sealed partial class PluginBrowserViewModel : ObservableObject
{
    readonly PluginScanService _scanner;
    readonly PluginMetaStore _meta;
    readonly Action<PluginInfo> _addRequested;
    List<PluginInfo> _all = [];
    readonly Dictionary<PluginInfo, PluginItem> _items = [];
    IReadOnlyList<(string Path, string Error)> _failures = [];
    bool _updatingFilters;

    public PluginBrowserViewModel(PluginScanService scanner, PluginMetaStore meta, Action<PluginInfo> addRequested)
    {
        _scanner = scanner;
        _meta = meta;
        _addRequested = addRequested;
        KindFilters =
        [
            new ApiItem<PluginKind?>(null, Strings.Library_KindAll),
            new ApiItem<PluginKind?>(PluginKind.Instrument, Tumiki.Core.Resources.Strings.Plugin_Kind_Instrument),
            new ApiItem<PluginKind?>(PluginKind.Effect, Tumiki.Core.Resources.Strings.Plugin_Kind_Effect),
            new ApiItem<PluginKind?>(PluginKind.MidiEffect, Tumiki.Core.Resources.Strings.Plugin_Kind_MidiEffect),
        ];
        FormatFilters =
        [
            new ApiItem<string?>(null, Strings.Library_FormatAll),
            new ApiItem<string?>("VST3", "VST3"),
            new ApiItem<string?>("VST2", "VST2"),
            new ApiItem<string?>("CLAP", "CLAP"),
            new ApiItem<string?>("DX", "DirectX"),
            new ApiItem<string?>("LV2", "LV2"),
        ];
        ViewFilters =
        [
            new ApiItem<LibraryView>(LibraryView.All, Strings.Library_ViewAll),
            new ApiItem<LibraryView>(LibraryView.Favorites, Strings.Library_ViewFavorites),
            new ApiItem<LibraryView>(LibraryView.Recent, Strings.Library_ViewRecent),
        ];
        SelectedKindFilter = KindFilters[0];
        SelectedFormatFilter = FormatFilters[0];
        SelectedViewFilter = ViewFilters[0];
        // 狭い欄に収まるよう、「絞り込まない」の項目は、短い名前にする
        VendorFilters = [new ApiItem<string?>(null, Strings.Library_VendorAll)];
        SelectedVendorFilter = VendorFilters[0];
        TagFilters = [new ApiItem<string?>(null, Strings.Library_TagAll)];
        SelectedTagFilter = TagFilters[0];
        SetResult(_scanner.FromCache());
    }

    public IReadOnlyList<ApiItem<PluginKind?>> KindFilters { get; }

    public IReadOnlyList<ApiItem<string?>> FormatFilters { get; }

    public IReadOnlyList<ApiItem<LibraryView>> ViewFilters { get; }

    /// <summary>スキャンで見つかった、すべてのプラグイン (「検索して追加」の候補に使う)。</summary>
    public IReadOnlyList<PluginInfo> AllPlugins => _all;

    public ObservableCollection<PluginItem> Plugins { get; } = [];

    [ObservableProperty]
    public partial ApiItem<PluginKind?> SelectedKindFilter { get; set; }

    [ObservableProperty]
    public partial ApiItem<string?> SelectedFormatFilter { get; set; }

    [ObservableProperty]
    public partial ApiItem<LibraryView> SelectedViewFilter { get; set; }

    [ObservableProperty]
    public partial IReadOnlyList<ApiItem<string?>> VendorFilters { get; set; }

    [ObservableProperty]
    public partial ApiItem<string?> SelectedVendorFilter { get; set; }

    [ObservableProperty]
    public partial IReadOnlyList<ApiItem<string?>> TagFilters { get; set; }

    [ObservableProperty]
    public partial ApiItem<string?> SelectedTagFilter { get; set; }

    [ObservableProperty]
    public partial string SearchText { get; set; } = "";

    [ObservableProperty]
    public partial PluginItem? SelectedPlugin { get; set; }

    [ObservableProperty]
    public partial string Status { get; set; } = "";

    [ObservableProperty]
    public partial bool IsScanning { get; set; }

    public bool HasFailures => _failures.Count > 0;

    partial void OnSearchTextChanged(string value) => ApplyFilter();

    partial void OnSelectedKindFilterChanged(ApiItem<PluginKind?> value) => ApplyFilter();

    partial void OnSelectedFormatFilterChanged(ApiItem<string?> value) => ApplyFilter();

    partial void OnSelectedViewFilterChanged(ApiItem<LibraryView> value) => ApplyFilter();

    partial void OnSelectedVendorFilterChanged(ApiItem<string?> value) => ApplyFilter();

    partial void OnSelectedTagFilterChanged(ApiItem<string?> value) => ApplyFilter();

    /// <summary>スキャンの結果が入れ替わったとき (起動時のキャッシュでは呼ばない。まだ購読されていないため)。</summary>
    public event EventHandler? ResultChanged;

    void SetResult(ScanResult result)
    {
        _all = [.. result.Plugins];
        _failures = result.Failures;
        // スキャンで見つけたもの (利用者が入れたもの) だけを、プロジェクトから読み込んでよいものにする
        PluginNodes.Trust.SetKnown(_all);
        PluginNodes.EditorTable.SetKnown(_all);
        ResultChanged?.Invoke(this, EventArgs.Empty);
        _items.Clear();
        foreach (var p in _all) _items[p] = new PluginItem(p, _meta, OnItemChanged, AskTags);
        OnPropertyChanged(nameof(HasFailures));
        RefreshFilterChoices();
        ApplyFilter();
    }

    /// <summary>開発元とタグの選択肢を、いまのプラグインとタグから作り直す。選んでいたものは、残っていれば選び直す。</summary>
    void RefreshFilterChoices()
    {
        _updatingFilters = true;
        try
        {
            var vendor = SelectedVendorFilter?.Api;
            VendorFilters = [new ApiItem<string?>(null, Strings.Library_VendorAll), .. PluginFilter.Vendors(_all).Select(v => new ApiItem<string?>(v, v))];
            SelectedVendorFilter = VendorFilters.FirstOrDefault(v => v.Api != null && string.Equals(v.Api, vendor, StringComparison.CurrentCultureIgnoreCase)) ?? VendorFilters[0];

            var tag = SelectedTagFilter?.Api;
            TagFilters = [new ApiItem<string?>(null, Strings.Library_TagAll), .. _meta.AllTags().Select(t => new ApiItem<string?>(t, t))];
            SelectedTagFilter = TagFilters.FirstOrDefault(t => t.Api != null && string.Equals(t.Api, tag, StringComparison.CurrentCultureIgnoreCase)) ?? TagFilters[0];
        }
        finally
        {
            _updatingFilters = false;
        }
    }

    /// <summary>お気に入りやタグが変わった: タグの選択肢を直し、いまの絞り込みに関わるときだけ、一覧を作り直す (作り直すと、スクロールの位置が戻るため)。</summary>
    void OnItemChanged()
    {
        RefreshFilterChoices();
        if (SelectedViewFilter.Api != LibraryView.All || SelectedTagFilter.Api != null || SearchText.Trim().Length > 0) ApplyFilter();
    }

    string? AskTags(string current) => Views.TextPromptWindow.Ask(
        Strings.Library_EditTagsTitle, Strings.Library_EditTagsPrompt, current);

    void ApplyFilter()
    {
        if (_updatingFilters) return;
        var criteria = new PluginFilterCriteria(SearchText, SelectedKindFilter?.Api, SelectedFormatFilter?.Api, SelectedVendorFilter?.Api,
            SelectedTagFilter?.Api, SelectedViewFilter?.Api ?? LibraryView.All);
        var matched = PluginFilter.Apply(_all, criteria, _meta);
        var selected = SelectedPlugin;
        Plugins.Clear();
        foreach (var p in matched) Plugins.Add(_items[p]);
        SelectedPlugin = selected != null && Plugins.Contains(selected) ? selected : null;
        if (!IsScanning)
            Status = _all.Count == 0 ? Strings.Library_NoPlugins : string.Format(Strings.Library_Count, Plugins.Count, _all.Count);
    }

    /// <summary>グラフに足した (最近使った順が変わった) あとに呼ぶ。「最近使った」の表示のときは、一覧を作り直す。</summary>
    public void RefreshAfterUse()
    {
        if (SelectedViewFilter.Api == LibraryView.Recent) ApplyFilter();
    }

    /// <summary>フォルダを調べる。新しいプラグインだけを読み込むので、2 回目以降は速い。</summary>
    [RelayCommand]
    public async Task ScanAsync()
    {
        if (IsScanning) return;
        IsScanning = true;
        Status = Strings.Library_Scanning;
        try
        {
            var progress = new Progress<string>(text => Status = string.Format(Strings.Library_ScanningItem, text));
            var result = await Task.Run(() => _scanner.ScanAsync(progress));
            SetResult(result);
        }
        catch (Exception ex)
        {
            Status = string.Format(Strings.Library_ScanFailed, ex.Message);
        }
        finally
        {
            IsScanning = false;
            ApplyFilter();
        }
    }

    [RelayCommand]
    void Add(PluginItem? item)
    {
        var plugin = (item ?? SelectedPlugin)?.Info;
        if (plugin == null) return;
        // 32bit のプラグインは、x86 の別プロセス (ブリッジ) で動かすので、そのまま追加できる
        if (plugin.Bitness == 32) Status = string.Format(Strings.Library_Plugin32Bit, plugin.Name);
        _addRequested(plugin);
    }

    [RelayCommand]
    void ShowFailures()
    {
        var text = string.Join(Environment.NewLine + Environment.NewLine, _failures.Select(f => $"{f.Path}{Environment.NewLine}  {f.Error}"));
        MessageBox.Show(text, string.Format(Strings.Library_FailedPluginsTitle, _failures.Count), MessageBoxButton.OK, MessageBoxImage.Information);
    }
}
