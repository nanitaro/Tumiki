// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Text.Json.Nodes;
using CommunityToolkit.Mvvm.ComponentModel;
using Tumiki.Audio.Nodes;
using Tumiki.Audio.Session;
using Tumiki.Core.Graph;
using Tumiki.Plugins;

namespace Tumiki.ViewModels;

/// <summary>ノードの設定欄の基底。値が変わったら設定を作り直してセッションへ渡す。</summary>
public abstract class NodeSettingsViewModel : ObservableObject
{
    readonly GraphSession _session;
    readonly Action<Guid> _onUpdated;
    bool _loading;

    protected NodeSettingsViewModel(GraphSession session, NodeModel model, Action<Guid> onUpdated)
    {
        _session = session;
        Model = model;
        _onUpdated = onUpdated;
    }

    protected NodeModel Model { get; }

    protected JsonObject Current => Model.Settings;

    /// <summary>初期値を読み込む間は、変更をセッションへ送らない。</summary>
    protected void Load(Action load)
    {
        _loading = true;
        try { load(); }
        finally { _loading = false; }
    }

    protected bool IsLoading => _loading;

    /// <summary>自分以外のノードの設定を変えたときに、画面へ知らせる。</summary>
    protected void NotifyUpdated(Guid id) => _onUpdated(id);

    protected void Commit(Action<JsonObject> edit)
    {
        if (_loading) return;
        var settings = (JsonObject)Current.DeepClone();
        edit(settings);
        // 履歴に積んで、元に戻せるようにする (続けて変えた分は、履歴の側で 1 つにまとめる)
        _session.History.Execute(new NodeSettingsCommand(Model.Id, Current, settings), _session);
        _onUpdated(Model.Id);
    }

    /// <summary>ノードが選ばれたときなど、ノードの中の状態 (遅延など) を読み直したいときに呼ぶ。</summary>
    public virtual void Refresh() { }

    public static NodeSettingsViewModel? Create(GraphSession session, NodeModel model, Action<Guid> onUpdated, PluginEditorManager editors,
        UserPresetStore? presets = null) => model.TypeId switch
    {
        _ when PluginNodes.IsPluginType(model.TypeId) && session.GetNode(model.Id) is BlockedPluginNode blocked =>
            new BlockedPluginSettingsViewModel(session, model, onUpdated, blocked),
        _ when PluginNodes.IsPluginType(model.TypeId) && session.GetNode(model.Id) is IPluginNode node =>
            new PluginSettingsViewModel(session, model, onUpdated, node, editors, presets),
        MidiMonitorNode.TypeId when session.GetNode(model.Id) is MidiMonitorNode monitor =>
            new MidiMonitorSettingsViewModel(session, model, onUpdated, monitor),
        AudioOutputNode.TypeId => new AudioIoSettingsViewModel(session, model, onUpdated, isOutput: true),
        AudioInputNode.TypeId => new AudioIoSettingsViewModel(session, model, onUpdated, isOutput: false),
        MidiOutputNode.TypeId => new MidiIoSettingsViewModel(session, model, onUpdated, isOutput: true),
        MidiInputNode.TypeId => new MidiIoSettingsViewModel(session, model, onUpdated, isOutput: false),
        GainNode.TypeId => new GainSettingsViewModel(session, model, onUpdated),
        SoundFontNode.TypeId => new SoundFontSettingsViewModel(session, model, onUpdated),
        TestToneNode.TypeId => new TestToneSettingsViewModel(session, model, onUpdated),
        MixerNode.TypeId => new MixerSettingsViewModel(session, model, onUpdated),
        DelayNode.TypeId => new DelaySettingsViewModel(session, model, onUpdated),
        FilePlayerNode.TypeId when session.GetNode(model.Id) is FilePlayerNode =>
            new FilePlayerSettingsViewModel(session, model, onUpdated),
        FileRecorderNode.TypeId when session.GetNode(model.Id) is FileRecorderNode recorder =>
            new FileRecorderSettingsViewModel(session, model, onUpdated, recorder),
        MidiFilePlayerNode.TypeId => new MidiFilePlayerSettingsViewModel(session, model, onUpdated),
        MidiFileRecorderNode.TypeId => new MidiFileRecorderSettingsViewModel(session, model, onUpdated),
        MidiChannelNode.TypeId => new MidiChannelSettingsViewModel(session, model, onUpdated),
        MidiChannelFilterNode.TypeId => new MidiChannelFilterSettingsViewModel(session, model, onUpdated),
        LevelMeterNode.TypeId when session.GetNode(model.Id) is LevelMeterNode meter =>
            new LevelMeterSettingsViewModel(session, model, onUpdated, meter),
        LoudnessMeterNode.TypeId => new LoudnessSettingsViewModel(session, model, onUpdated),
        CommentNode.TypeId => new CommentSettingsViewModel(session, model, onUpdated),
        _ when model.TypeId.StartsWith("fx.", StringComparison.Ordinal) && session.GetNode(model.Id) is EffectNode effect =>
            new EffectSettingsViewModel(session, model, onUpdated, effect),
        AnalyzerNode.TypeId => new AnalyzerSettingsViewModel(session, model, onUpdated),
        MetronomeNode.TypeId => new MetronomeSettingsViewModel(session, model, onUpdated),
        KeyboardNode.TypeId => new KeyboardSettingsViewModel(session, model, onUpdated),
        MidiTransposeNode.TypeId => new MidiTransposeSettingsViewModel(session, model, onUpdated),
        MidiVelocityNode.TypeId => new MidiVelocitySettingsViewModel(session, model, onUpdated),
        MidiSplitNode.TypeId => new MidiSplitSettingsViewModel(session, model, onUpdated),
        MidiCcNode.TypeId => new MidiCcSettingsViewModel(session, model, onUpdated),
        MidiArpeggiatorNode.TypeId => new MidiArpeggiatorSettingsViewModel(session, model, onUpdated),
        MidiResetNode.TypeId => new MidiResetSettingsViewModel(session, model, onUpdated),
        _ => null,
    };
}
