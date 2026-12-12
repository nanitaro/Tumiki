// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Tumiki.Audio.Session;
using Tumiki.Core.Graph;
using Tumiki.Plugins;
using Tumiki.Resources;

namespace Tumiki.ViewModels;

/// <summary>
/// プラグイン (VST3 / VST2 / CLAP / DirectX / LV2) のノードの設定欄: エディタ、プリセット、プログラムチェンジ (方法・バンク・マップ)、MIDI ラーン。
/// </summary>
public sealed partial class PluginSettingsViewModel : NodeSettingsViewModel
{
    readonly GraphSession _session;
    readonly IPluginNode _node;
    readonly PluginEditorManager _editors;

    public PluginSettingsViewModel(GraphSession session, NodeModel model, Action<Guid> onUpdated, IPluginNode node, PluginEditorManager editors,
        UserPresetStore? presets = null)
        : base(session, model, onUpdated)
    {
        _session = session;
        _node = node;
        _editors = editors;
        Presets = new(node, () => Current, Commit, text => Message = text, presets, Refresh);
        Programs = new(node, () => Current, Commit, text => Message = text);
        MidiLearn = new(node, () => Current, Commit, text => Message = text);
        ParameterList = new(node, text => Message = text);
        Load(() => ForceBridge = Current["bridge"]?.GetValue<bool>() ?? false);
        Refresh();
    }

    public PluginPresetSettingsViewModel Presets { get; }
    public PluginProgramSettingsViewModel Programs { get; }
    public PluginMidiLearnViewModel MidiLearn { get; }
    public PluginParameterListViewModel ParameterList { get; }

    /// <summary>この設定欄が扱うノード。作り直されて別物になったら、設定欄も作り直す (<see cref="MainViewModel"/>)。</summary>
    internal IPluginNode Node => _node;

    public string Header => $"{_node.Name} ({_node.Format})";

    public string FilePath => _node.FilePath;

    public bool IsLoaded => _node.IsLoaded;

    /// <summary>
    /// 「エディタを開く」を出すか。読み込めてエディタが無いと分かったときだけ隠す
    /// (読み込めていないときは有無が分からないので、押せないボタンとして出しておく)。
    /// </summary>
    public bool ShowEditorButton => !_node.IsLoaded || _node.HasEditor;

    /// <summary>プラグインが自分の画面を持つか (読み込めていないときの値は当てにならないので、<see cref="IsLoaded"/> と一緒に見る)。</summary>
    public bool HasEditor => _node.HasEditor;

    public bool HasError => _node.Error != null;

    public string Status
    {
        get
        {
            if (_node.Error != null) return string.Format(Strings.Common_CannotLoad, _node.Error);
            var kind = _node.IsInstrument ? Tumiki.Core.Resources.Strings.Plugin_Kind_Instrument : Tumiki.Core.Resources.Strings.Plugin_Kind_Effect;
            var rate = _session.IsRunning ? _session.Format.SampleRate : _session.Settings.SampleRate;
            var latency = _node.LatencySamples;
            var lines = new List<string> { string.Format(Strings.Settings_Plugin_InfoLine, kind, latency, 1000.0 * latency / rate) };
            if (_node.StateWarning != null) lines.Add(_node.StateWarning);
            if (_node.ControlSurface.IsBusy) lines.Add(Strings.Settings_Plugin_LoadingProgram);
            if (_node.ControlSurface.LastError != null) lines.Add(string.Format(Strings.Settings_Plugin_ProgramFailed, _node.ControlSurface.LastError));
            return string.Join(Environment.NewLine, lines);
        }
    }

    [ObservableProperty]
    public partial string Message { get; set; } = "";

    // ---- 別プロセス (ブリッジ) ----

    public bool IsBridged => _node is IBridgedNode;

    /// <summary>ブリッジの状態の表示。別プロセスでないときは空。</summary>
    public string BridgeStatus
    {
        get
        {
            if (_node is not IBridgedNode bridged) return "";
            var state = bridged.IsBridgeAlive ? Strings.Settings_Plugin_BridgeRunning : Strings.Settings_Plugin_BridgeStopped;
            var missed = bridged.MissedBlocks > 0 ? string.Format(Strings.Settings_Plugin_MissedBlocks, bridged.MissedBlocks) : "";
            return $"{bridged.BridgeDescription}: {state}{missed}";
        }
    }

    public bool CanRestartBridge => _node is IBridgedNode { IsBridgeAlive: false };

    /// <summary>
    /// 「別プロセスで動かす」を出すか。32bit のプラグインは設定によらず別プロセスでしか動かないので、選んでも意味がなく、出さない。
    /// </summary>
    public bool ShowForceBridge => _node is not IBridgedNode { RequiresBridge: true };

    /// <summary>32bit でなくても、プラグインを別プロセスで動かす (落ちても本体に影響しない)。</summary>
    [ObservableProperty]
    public partial bool ForceBridge { get; set; }

    partial void OnForceBridgeChanged(bool value)
    {
        if (IsLoading) return;
        // ノードを作り直すので、捨てるノードのエディタ窓を先に閉じる
        _editors.Close(Model.Id);
        Commit(s =>
        {
            // 今の音色や設定を先に取り出して、新しいノードに引き継ぐ
            (_node as Tumiki.Audio.Engine.IStatefulNode)?.CaptureState(s);
            s["bridge"] = value;
        });
    }

    [RelayCommand]
    void RestartBridge()
    {
        if (_node is IBridgedNode bridged) bridged.Restart();
        Message = _node.IsLoaded ? Strings.Settings_Plugin_BridgeRestarted : string.Format(Strings.Settings_Plugin_BridgeRestartFailed, _node.Error);
        Refresh();
    }

    public override void Refresh()
    {
        OnPropertyChanged(nameof(BridgeStatus));
        OnPropertyChanged(nameof(CanRestartBridge));
        OnPropertyChanged(nameof(Status));
        OnPropertyChanged(nameof(IsLoaded));
        OnPropertyChanged(nameof(ShowEditorButton));
        OnPropertyChanged(nameof(HasError));
        Programs.Refresh();
        MidiLearn.Refresh();
        Presets.Refresh();
        ParameterList.Refresh();
    }

    // ---- エディタとプリセット ----

    [RelayCommand]
    void OpenEditor() => Message = _editors.Open(Model.Id, _node) ?? "";

    /// <summary>パラメータの一覧を操作する窓を開く (エディタの有無に関係なく使える)。</summary>
    [RelayCommand]
    void OpenGenericEditor() => Message = _editors.OpenGeneric(Model.Id, _node) ?? "";
}
