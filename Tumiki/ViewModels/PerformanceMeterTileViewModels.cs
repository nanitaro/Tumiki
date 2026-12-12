// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Tumiki.Audio.Nodes;
using Tumiki.Core.Project;
using Tumiki.Resources;

namespace Tumiki.ViewModels;

/// <summary>レベルメーター。設定欄とは別のピーク (<see cref="LevelMeterNode.TakeViewPeak"/>) を読むので、奪い合わない。</summary>
public sealed class PerformanceLevelTileViewModel(PerformanceViewModel owner, PerformanceTile tile) : PerformanceTileViewModel(owner, tile)
{
    LevelMeterNode? _node;

    public override string KindText => Strings.Performance_KindLevelMeter;

    public ObservableCollection<LevelMeterChannelViewModel> Meters { get; } = [];

    public override void Poll(bool slow)
    {
        if (slow)
        {
            RefreshTitle();
            if (!CheckAvailable()) return;
        }
        else if (!IsAvailable)
        {
            return;
        }
        var node = Owner.Session.GetNode(Tile.NodeId) as LevelMeterNode;
        if (!ReferenceEquals(node, _node))
        {
            _node = node;
            Meters.Clear();
            for (int c = 0; c < (node?.Channels ?? 0); c++) Meters.Add(new LevelMeterChannelViewModel(c + 1));
        }
        if (node == null) return;
        for (int c = 0; c < Meters.Count; c++) Meters[c].Update(node.TakeViewPeak(c));
    }
}

/// <summary>ラウドネスメーター (M / S / I と True Peak を、大きな数字で)。</summary>
public sealed partial class PerformanceLoudnessTileViewModel(PerformanceViewModel owner, PerformanceTile tile) : PerformanceTileViewModel(owner, tile)
{
    public override string KindText => Strings.Performance_KindLoudness;

    /// <summary>無音のときは、-1766 LUFS のような、意味のない大きな負の数が出るので、-120 より小さい値は「測れていない」として「—」にする。</summary>
    static string Show(double value, string unit) => value < -120 ? "—" : LoudnessSettingsViewModel.Format(value, unit);

    [ObservableProperty]
    public partial string Momentary { get; set; } = "—";

    [ObservableProperty]
    public partial string ShortTerm { get; set; } = "—";

    [ObservableProperty]
    public partial string Integrated { get; set; } = "—";

    [ObservableProperty]
    public partial string TruePeak { get; set; } = "—";

    public override void Poll(bool slow)
    {
        if (slow)
        {
            RefreshTitle();
            if (!CheckAvailable()) return;
        }
        else if (!IsAvailable)
        {
            return;
        }
        if (Owner.Session.GetNode(Tile.NodeId) is not LoudnessMeterNode node) return;
        Momentary = Show(node.Momentary, "LUFS");
        ShortTerm = Show(node.ShortTerm, "LUFS");
        Integrated = Show(node.Integrated, "LUFS");
        TruePeak = Show(node.TruePeakDb, "dBTP");
    }
}
