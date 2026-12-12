// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using Tumiki.Audio.Nodes;
using Tumiki.Audio.Session;
using Tumiki.Resources;

namespace Tumiki.Views;

/// <summary>読み込み済み音源のメタデータだけを表示する。音源が入れ替わったら閉じる。</summary>
public partial class SoundFontCatalogWindow : Window
{
    static readonly Dictionary<(GraphSession, Guid), SoundFontCatalogWindow> s_windows = [];
    readonly GraphSession _session;
    readonly Guid _nodeId;
    readonly SoundFontNode _node;
    readonly ICollectionView _view;
    readonly int _total;

    internal SoundFontCatalogWindow(GraphSession session, Guid nodeId, SoundFontNode node)
    {
        InitializeComponent();
        _session = session;
        _nodeId = nodeId;
        _node = node;
        Title = $"{node.CatalogTitle} — {System.IO.Path.GetFileName(node.SourcePath)}";
        SourceInfo.Text = node.SourcePath + "\n" + (node.CatalogDescription.Length > 0 ? node.CatalogDescription : node.FileInfo);
        bool sf2 = node.CatalogKind == SoundFontCatalogKind.Presets;
        var entries = sf2 ? node.Presets.Cast<ISoundFontCatalogEntry>().ToList() : node.Regions.Cast<ISoundFontCatalogEntry>().ToList();
        _total = entries.Count;
        _view = CollectionViewSource.GetDefaultView(entries);
        _view.Filter = item => item is ISoundFontCatalogEntry entry &&
            entry.SearchText.Contains(Search.Text.Trim(), StringComparison.OrdinalIgnoreCase);
        if (sf2)
        {
            AddColumn(Strings.SoundFontCatalog_Bank, nameof(SoundFontPresetInfo.Bank), 80);
            AddColumn(Strings.SoundFontCatalog_Program, nameof(SoundFontPresetInfo.Program), 100);
            AddColumn(Strings.SoundFontCatalog_PresetName, nameof(SoundFontPresetInfo.Name), 340);
            AddColumn(Strings.SoundFontCatalog_Kind, nameof(SoundFontPresetInfo.Kind), 100);
            _view.SortDescriptions.Add(new(nameof(SoundFontPresetInfo.Bank), ListSortDirection.Ascending));
            _view.SortDescriptions.Add(new(nameof(SoundFontPresetInfo.Program), ListSortDirection.Ascending));
            DetailLabel.Text = Strings.SoundFontCatalog_PresetInfo;
        }
        else
        {
            AddColumn(Strings.SoundFontCatalog_Number, nameof(SoundFontRegionInfo.Number), 60);
            AddColumn(Strings.SoundFontCatalog_Sample, nameof(SoundFontRegionInfo.Sample), 260);
            AddColumn(Strings.SoundFontCatalog_KeyRange, nameof(SoundFontRegionInfo.Keys), 90);
            AddColumn(Strings.SoundFontCatalog_Velocity, nameof(SoundFontRegionInfo.Velocities), 90);
            AddColumn(Strings.SoundFontCatalog_RootKey, nameof(SoundFontRegionInfo.RootKey), 70);
            AddColumn(Strings.SoundFontCatalog_Keyswitch, nameof(SoundFontRegionInfo.Keyswitch), 220);
            AddColumn(Strings.SoundFontCatalog_Trigger, nameof(SoundFontRegionInfo.Trigger), 90);
            AddColumn(Strings.SoundFontCatalog_Conditions, nameof(SoundFontRegionInfo.Conditions), 280);
            AddColumn(Strings.SoundFontCatalog_Status, nameof(SoundFontRegionInfo.Status), 150);
            DetailLabel.Text = Strings.SoundFontCatalog_RegionInfo;
        }
        Entries.ItemsSource = _view;
        RefreshCount();
        _session.Changed += OnSessionChanged;
        Closed += OnClosed;
    }

    public static void ShowFor(GraphSession session, Guid nodeId)
    {
        if (session.GetNode(nodeId) is not SoundFontNode { HasCatalog: true } node) return;
        if (s_windows.TryGetValue((session, nodeId), out var existing))
        {
            if (existing.WindowState == WindowState.Minimized) existing.WindowState = WindowState.Normal;
            existing.Activate();
            return;
        }
        var window = new SoundFontCatalogWindow(session, nodeId, node) { Owner = Application.Current.MainWindow };
        s_windows[(session, nodeId)] = window;
        window.Show();
        window.Search.Focus();
    }

    void AddColumn(string header, string property, double width) => Entries.Columns.Add(new DataGridTextColumn
    {
        Header = header, Binding = new Binding(property), SortMemberPath = property, Width = width,
    });

    void OnSearchChanged(object sender, TextChangedEventArgs e)
    {
        if (_view == null) return; // InitializeComponent 中にも呼ばれる
        _view.Refresh();
        RefreshCount();
    }

    void RefreshCount() => EntryCount.Text = string.Format(Strings.SoundFontCatalog_Count, _view.Cast<object>().Count(), _total);
    void OnSelectionChanged(object sender, SelectionChangedEventArgs e) =>
        Detail.Text = (Entries.SelectedItem as ISoundFontCatalogEntry)?.Detail ?? "";
    void OnSessionChanged(object? sender, EventArgs e)
    {
        if (!ReferenceEquals(_session.GetNode(_nodeId), _node)) Close();
    }
    void OnClosed(object? sender, EventArgs e)
    {
        _session.Changed -= OnSessionChanged;
        s_windows.Remove((_session, _nodeId));
    }
    void OnClose(object sender, RoutedEventArgs e) => Close();
    void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) { Close(); e.Handled = true; }
    }
}
