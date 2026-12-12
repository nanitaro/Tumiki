// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Collections.ObjectModel;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;
using Tumiki.Plugins.Scanning;
using Tumiki.Resources;

namespace Tumiki.ViewModels;

/// <summary>検索フォルダの一覧の 1 行。既定のフォルダはチェックで外し、追加したフォルダは削除できる。</summary>
public sealed partial class SearchPathItem(string path, string source, bool isUser, bool isEnabled) : ObservableObject
{
    public string Path { get; } = path;

    public string Source { get; } = source;

    public bool IsUser { get; } = isUser;

    public bool Exists { get; } = Directory.Exists(path);

    [ObservableProperty]
    public partial bool IsEnabled { get; set; } = isEnabled;
}

/// <summary>プラグインの検索フォルダの設定。OK のときだけ Apply でサービスに書き戻す。</summary>
public sealed partial class SearchPathsViewModel : ObservableObject
{
    public SearchPathsViewModel(PluginScanService scanner)
    {
        var disabled = new HashSet<string>(scanner.DisabledSearchPaths, StringComparer.OrdinalIgnoreCase);
        // 同じフォルダが複数の形式の既定に入ることがあるので、種類をまとめて 1 行にする
        var defaults = new List<(string Path, List<string> Formats)>();
        foreach (var (paths, format) in new[] { (scanner.DefaultVst3SearchPaths(), "VST3"), (scanner.DefaultVst2SearchPaths(), "VST2"), (scanner.DefaultClapSearchPaths(), "CLAP"), (scanner.DefaultLv2SearchPaths(), "LV2") })
        {
            foreach (var path in paths)
            {
                var found = defaults.FindIndex(d => string.Equals(d.Path, path, StringComparison.OrdinalIgnoreCase));
                if (found >= 0) defaults[found].Formats.Add(format);
                else defaults.Add((path, [format]));
            }
        }
        foreach (var (path, formats) in defaults)
            Items.Add(new SearchPathItem(path, string.Format(Strings.SearchPaths_DefaultKind, string.Join(" / ", formats)), isUser: false, isEnabled: !disabled.Contains(path)));
        foreach (var path in scanner.ExtraSearchPaths)
            Items.Add(new SearchPathItem(path, Strings.SearchPaths_AddedKind, isUser: true, isEnabled: !disabled.Contains(path)));
    }

    public ObservableCollection<SearchPathItem> Items { get; } = [];

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RemoveCommand))]
    public partial SearchPathItem? SelectedItem { get; set; }

    [RelayCommand]
    void Add()
    {
        var dialog = new OpenFolderDialog { ClientGuid = FileDialogClientGuids.PluginSearchFolder, Title = Strings.SearchPaths_PickFolder, Multiselect = true };
        if (dialog.ShowDialog() != true) return;
        foreach (var path in dialog.FolderNames)
        {
            var existing = Items.FirstOrDefault(i => string.Equals(i.Path, path, StringComparison.OrdinalIgnoreCase));
            if (existing != null)
            {
                // 外していた既定のフォルダを選び直したときは、有効に戻すだけにする
                existing.IsEnabled = true;
                SelectedItem = existing;
                continue;
            }
            var item = new SearchPathItem(path, Strings.SearchPaths_AddedKind, isUser: true, isEnabled: true);
            Items.Add(item);
            SelectedItem = item;
        }
    }

    bool CanRemove() => SelectedItem?.IsUser == true;

    [RelayCommand(CanExecute = nameof(CanRemove))]
    void Remove()
    {
        if (SelectedItem is not { IsUser: true } item) return;
        Items.Remove(item);
        SelectedItem = null;
    }

    /// <summary>画面の内容をサービスに書き戻して保存する。チェックを外したフォルダは、既定でも追加でも、一覧に残したまま探さない。</summary>
    public void Apply(PluginScanService scanner)
    {
        scanner.ExtraSearchPaths.Clear();
        scanner.ExtraSearchPaths.AddRange(Items.Where(i => i.IsUser).Select(i => i.Path));
        scanner.DisabledSearchPaths.Clear();
        scanner.DisabledSearchPaths.AddRange(Items.Where(i => !i.IsEnabled).Select(i => i.Path));
        scanner.SaveSearchSettings();
    }
}
