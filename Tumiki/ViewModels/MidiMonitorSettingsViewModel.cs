// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Tumiki.Audio.Nodes;
using Tumiki.Audio.Session;
using Tumiki.Core.Graph;

namespace Tumiki.ViewModels;

/// <summary>MIDI モニターの設定欄: 届いたメッセージを新しい順に表示する。</summary>
public sealed partial class MidiMonitorSettingsViewModel : NodeSettingsViewModel
{
    const int Lines = 40;
    readonly GraphSession _session;
    readonly MidiMonitorNode _node;
    long _shown = -1;

    public MidiMonitorSettingsViewModel(GraphSession session, NodeModel model, Action<Guid> onUpdated, MidiMonitorNode node)
        : base(session, model, onUpdated)
    {
        _session = session;
        _node = node;
        Load(() => ShowLog = NodeSettings.GetBool(Current, "showLog", true));
    }

    public ObservableCollection<string> Messages { get; } = [];

    [ObservableProperty]
    public partial bool ShowLog { get; set; } = true;

    partial void OnShowLogChanged(bool value)
    {
        Commit(s => s["showLog"] = value);
        _shown = -1;
        if (value) Refresh();
        else Messages.Clear();
    }

    [RelayCommand]
    void OpenMonitor() => Views.MidiMonitorWindow.ShowFor(_session, Model.Id, this);

    public override void Refresh()
    {
        var showLog = NodeSettings.GetBool(Current, "showLog", true);
        if (showLog != ShowLog) Load(() => ShowLog = showLog);
        if (!ShowLog) return;
        var total = _node.TotalCount;
        if (total == _shown) return;
        _shown = total;
        Messages.Clear();
        foreach (var m in _node.Recent(Lines)) Messages.Add($"#{m.Sequence}  {m.Describe()}");
    }
}
