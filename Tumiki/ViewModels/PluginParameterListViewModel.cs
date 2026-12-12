// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using Tumiki.Plugins;
using Tumiki.Plugins.Control;
using Tumiki.Resources;

namespace Tumiki.ViewModels;

/// <summary>パラメータの検索と操作。開いている間だけ値を読み、行を保って更新する。</summary>
public sealed partial class PluginParameterListViewModel : ObservableObject
{
    readonly IPluginNode _node;
    readonly Action<string> _report;

    public PluginParameterListViewModel(IPluginNode node, Action<string> report)
    {
        _node = node;
        _report = report;
    }

    // ---- パラメータ一覧 (エディタのないプラグインでも、つまみを操作できる) ----

    public ObservableCollection<ParameterRow> ParameterRows { get; } = [];

    System.ComponentModel.ICollectionView? _parameterView;

    /// <summary>名前で絞り込んだ一覧。</summary>
    public System.ComponentModel.ICollectionView ParameterView => _parameterView ??= CreateParameterView();

    System.ComponentModel.ICollectionView CreateParameterView()
    {
        var view = System.Windows.Data.CollectionViewSource.GetDefaultView(ParameterRows);
        view.Filter = o => ParameterFilter.Length == 0 || (o is ParameterRow row && row.Name.Contains(ParameterFilter, StringComparison.CurrentCultureIgnoreCase));
        return view;
    }

    [ObservableProperty]
    public partial string ParameterFilter { get; set; } = "";

    partial void OnParameterFilterChanged(string value) => ParameterView.Refresh();

    /// <summary>一覧を開いている間だけ、プラグインの値を読みに行く (パラメータが多いプラグインや、別プロセスのプラグインで重くならないように)。</summary>
    [ObservableProperty]
    public partial bool ParametersExpanded { get; set; }

    [ObservableProperty]
    public partial string ParameterSummary { get; set; } = "";

    partial void OnParametersExpandedChanged(bool value)
    {
        if (value) UpdateParameters();
    }

    void UpdateParameters()
    {
        IReadOnlyList<ParameterValue> values;
        try
        {
            values = _node.GetParameterValues();
        }
        catch (Exception ex)
        {
            ParameterSummary = string.Format(Strings.Settings_Parameters_ReadFailed, ex.Message);
            return;
        }

        ParameterRow.Sync(ParameterRows, values, SendParameter);
        ParameterSummary = values.Count == 0 ? Strings.Settings_Parameters_None : string.Format(Strings.Settings_Parameters_Count, values.Count);
    }

    void SendParameter(string key, double value)
    {
        try
        {
            _node.SetParameterValue(key, value);
        }
        catch (Exception ex)
        {
            _report(string.Format(Strings.Settings_Parameters_SetFailed, ex.Message));
        }
    }

    public void Refresh()
    {
        if (ParametersExpanded) UpdateParameters();
    }
}
