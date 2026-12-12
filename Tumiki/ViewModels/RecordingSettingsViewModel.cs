// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using CommunityToolkit.Mvvm.ComponentModel;
using Tumiki.Audio.Nodes;
using Tumiki.Audio.Session;
using Tumiki.Core.Graph;

namespace Tumiki.ViewModels;

/// <summary>音声と MIDI の録音条件を、同じ排他制御と 1 回の履歴操作で切り替える。</summary>
public abstract partial class RecordingSettingsViewModel(GraphSession session, NodeModel model, Action<Guid> onUpdated)
    : NodeSettingsViewModel(session, model, onUpdated)
{
    bool _switchingTrigger;

    [ObservableProperty]
    public partial bool RecordAlways { get; set; }

    [ObservableProperty]
    public partial bool RecordWhilePlaying { get; set; }

    /// <summary>初期値を読み込む Load の中で呼ぶ。保存形式は既存の 2 つのフラグを保つ。</summary>
    protected void LoadRecordingTrigger()
    {
        var trigger = RecordTriggers.From(Current["armed"]?.GetValue<bool>() ?? false, Current["followTransport"]?.GetValue<bool>() ?? true);
        RecordAlways = trigger == RecordTrigger.Always;
        RecordWhilePlaying = trigger == RecordTrigger.WhilePlaying;
    }

    partial void OnRecordAlwaysChanged(bool value) => OnTriggerChecked(value, RecordTrigger.Always);

    partial void OnRecordWhilePlayingChanged(bool value) => OnTriggerChecked(value, RecordTrigger.WhilePlaying);

    protected virtual void OnRecordingTriggerChanged() { }

    protected virtual void OnRecordingTriggerCommitted() { }

    void OnTriggerChecked(bool value, RecordTrigger trigger)
    {
        OnRecordingTriggerChanged();
        if (_switchingTrigger || IsLoading) return;
        if (value)
        {
            _switchingTrigger = true;
            try
            {
                if (trigger == RecordTrigger.Always) RecordWhilePlaying = false;
                else RecordAlways = false;
            }
            finally { _switchingTrigger = false; }
        }
        // 両方のフラグを一緒に書き、取り消し 1 回で元に戻せるようにする。
        var now = RecordAlways ? RecordTrigger.Always : RecordWhilePlaying ? RecordTrigger.WhilePlaying : RecordTrigger.Off;
        Commit(settings =>
        {
            settings["armed"] = now.IsArmed();
            if (now.FollowTransport() is { } follow) settings["followTransport"] = follow;
        });
        OnRecordingTriggerCommitted();
    }
}
