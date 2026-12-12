// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using CommunityToolkit.Mvvm.ComponentModel;
using Tumiki.Audio.Nodes;
using Tumiki.Audio.Session;
using Tumiki.Core.Graph;

namespace Tumiki.ViewModels;

/// <summary>メトロノームの設定欄。</summary>
public sealed partial class MetronomeSettingsViewModel : NodeSettingsViewModel
{
    public MetronomeSettingsViewModel(GraphSession session, NodeModel model, Action<Guid> onUpdated) : base(session, model, onUpdated)
    {
        Load(() =>
        {
            LevelDb = NodeSettings.GetDouble(Current, "levelDb", -12);
            Accent = Current["accent"]?.GetValue<bool>() ?? true;
            WhenStopped = Current["whenStopped"]?.GetValue<bool>() ?? false;
        });
    }

    [ObservableProperty]
    public partial double LevelDb { get; set; }

    [ObservableProperty]
    public partial bool Accent { get; set; }

    [ObservableProperty]
    public partial bool WhenStopped { get; set; }

    partial void OnLevelDbChanged(double value) => Commit(s => s["levelDb"] = Math.Round(value, 1));

    partial void OnAccentChanged(bool value) => Commit(s => s["accent"] = value);

    partial void OnWhenStoppedChanged(bool value) => Commit(s => s["whenStopped"] = value);
}
