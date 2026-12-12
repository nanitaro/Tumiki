// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Tumiki.Audio.Control;
using Tumiki.Audio.Nodes;
using Tumiki.Core.Graph;
using Tumiki.Core.Project;
using Tumiki.Resources;

namespace Tumiki.ViewModels;

/// <summary>ゲインのノードのゲイン (dB)。動かすと、外部操作と同じ道で反映する。</summary>
public sealed partial class PerformanceGainTileViewModel(PerformanceViewModel owner, PerformanceTile tile) : PerformanceTileViewModel(owner, tile)
{
    bool _updating;
    long _lastEdit = PerformanceEditGuard.Never;

    public override string KindText => Strings.Performance_KindGain;

    public double Minimum => -60;

    public double Maximum => 12;

    [ObservableProperty]
    public partial double GainDb { get; set; }

    [ObservableProperty]
    public partial string Display { get; set; } = "0.0 dB";

    partial void OnGainDbChanged(double value)
    {
        Display = $"{value:F1} dB";
        if (_updating) return;
        _lastEdit = PerformanceEditGuard.Now;
        Owner.Session.ControlNode(ControlKind.Gain, Tile.NodeId, value);
    }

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
        // つまんでいる間は、書き戻さない (動かした値が、読み直しで元に戻って、つまみが暴れるため)
        if (PerformanceEditGuard.Now - _lastEdit < PerformanceEditGuard.HoldMilliseconds || Model is not { } model) return;
        var value = NodeSettings.GetDouble(model.Settings, "gainDb", 0);
        if (Math.Abs(value - GainDb) < 0.05) return;
        _updating = true;
        try { GainDb = value; }
        finally { _updating = false; }
    }
}

/// <summary>ミュート / バイパスの、大きな切り替えボタン。</summary>
public sealed partial class PerformanceToggleTileViewModel(PerformanceViewModel owner, PerformanceTile tile, NodeMode mode) : PerformanceTileViewModel(owner, tile)
{
    public override string KindText => mode == NodeMode.Mute ? Strings.Performance_KindMute : Strings.Performance_KindBypass;

    /// <summary>ボタンに出す文字 (入っているときは、状態がわかる文字にする)。</summary>
    [ObservableProperty]
    public partial string ButtonText { get; set; } = "";

    [ObservableProperty]
    public partial bool IsOn { get; set; }

    [ObservableProperty]
    public partial bool CanToggle { get; set; } = true;

    protected override string DefaultTitle => string.Format(Strings.Performance_DefaultTitle, NodeName, KindText);

    [RelayCommand]
    void Toggle()
    {
        if (!Owner.CanOperate) return;
        Owner.Session.ControlNode(mode == NodeMode.Mute ? ControlKind.Mute : ControlKind.Bypass, Tile.NodeId, ControlCommand.Toggle);
        Poll(slow: false);
    }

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
        if (Model is not { } model) return;
        IsOn = model.Mode == mode;
        CanToggle = mode == NodeMode.Mute || model.CanBypass;
        ButtonText = IsOn ? (mode == NodeMode.Mute ? Strings.Performance_Muted : Strings.Performance_Bypassed) : (mode == NodeMode.Mute ? Strings.Performance_KindMute : Strings.Performance_KindBypass);
        Message = CanToggle ? "" : Strings.Performance_CannotBypass;
    }
}
