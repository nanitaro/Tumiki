// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Tumiki.Audio.Nodes;
using Tumiki.Audio.Session;
using Tumiki.Core.Graph;

namespace Tumiki.ViewModels;

/// <summary>ラウドネスメーターの設定欄: 5 つの値の表示と、リセット、「再生中だけ測る」。</summary>
public sealed partial class LoudnessSettingsViewModel : NodeSettingsViewModel
{
    readonly GraphSession _session;

    public LoudnessSettingsViewModel(GraphSession session, NodeModel model, Action<Guid> onUpdated) : base(session, model, onUpdated)
    {
        _session = session;
        Load(() => WhilePlaying = Current["whilePlaying"]?.GetValue<bool>() ?? false);
        Refresh();
    }

    [ObservableProperty]
    public partial bool WhilePlaying { get; set; }

    [ObservableProperty]
    public partial string Momentary { get; set; } = "—";

    [ObservableProperty]
    public partial string ShortTerm { get; set; } = "—";

    [ObservableProperty]
    public partial string Integrated { get; set; } = "—";

    [ObservableProperty]
    public partial string Range { get; set; } = "—";

    [ObservableProperty]
    public partial string TruePeak { get; set; } = "—";

    partial void OnWhilePlayingChanged(bool value) => Commit(s => s["whilePlaying"] = value);

    [RelayCommand]
    void Reset()
    {
        (_session.GetNode(Model.Id) as LoudnessMeterNode)?.RequestReset();
        // 次のブロックで測り直すので、表示は、すぐ消しておく
        Momentary = ShortTerm = Integrated = Range = TruePeak = "—";
    }

    /// <summary>値を文字にする (まだ測れていなければ「—」)。</summary>
    public static string Format(double value, string unit) =>
        double.IsNaN(value) || double.IsNegativeInfinity(value) ? "—" : $"{value:F1} {unit}";

    public override void Refresh()
    {
        if (_session.GetNode(Model.Id) is not LoudnessMeterNode node) return;
        Momentary = Format(node.Momentary, "LUFS");
        ShortTerm = Format(node.ShortTerm, "LUFS");
        Integrated = Format(node.Integrated, "LUFS");
        Range = Format(node.LoudnessRange, "LU");
        TruePeak = Format(node.TruePeakDb, "dBTP");
    }
}
