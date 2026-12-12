// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Collections.ObjectModel;
using System.Text.Json.Nodes;
using CommunityToolkit.Mvvm.ComponentModel;
using Tumiki.Audio.Nodes;
using Tumiki.Audio.Session;
using Tumiki.Core.Graph;
using Tumiki.Resources;

namespace Tumiki.ViewModels;

/// <summary>MIDI チャンネル変換の設定。0 は「すべて」「今のまま」を表す。</summary>
public sealed partial class MidiChannelSettingsViewModel : NodeSettingsViewModel
{
    public MidiChannelSettingsViewModel(GraphSession session, NodeModel model, Action<Guid> onUpdated) : base(session, model, onUpdated)
    {
        FromChoices = [new(0, Strings.Common_All), .. Enumerable.Range(1, 16).Select(c => new ApiItem<int>(c, c.ToString()))];
        ToChoices = [new(0, Strings.Settings_Channel_Keep), .. Enumerable.Range(1, 16).Select(c => new ApiItem<int>(c, c.ToString()))];
        Load(() =>
        {
            SelectedFrom = FromChoices.First(c => c.Api == NodeSettings.GetInt(Current, "from", 0));
            SelectedTo = ToChoices.First(c => c.Api == NodeSettings.GetInt(Current, "to", 0));
            PassOthers = Current["passOthers"]?.GetValue<bool>() ?? false;
        });
    }

    public IReadOnlyList<ApiItem<int>> FromChoices { get; }

    public IReadOnlyList<ApiItem<int>> ToChoices { get; }

    [ObservableProperty]
    public partial ApiItem<int>? SelectedFrom { get; set; }

    [ObservableProperty]
    public partial ApiItem<int>? SelectedTo { get; set; }

    [ObservableProperty]
    public partial bool PassOthers { get; set; }

    partial void OnSelectedFromChanged(ApiItem<int>? value) => Commit(s => s["from"] = value?.Api ?? 0);

    partial void OnSelectedToChanged(ApiItem<int>? value) => Commit(s => s["to"] = value?.Api ?? 0);

    partial void OnPassOthersChanged(bool value) => Commit(s => s["passOthers"] = value);
}

/// <summary>MIDI リセットの設定欄。種類とデバイス ID を選び、ボタンでノードへ送らせる。</summary>
public sealed partial class MidiResetSettingsViewModel : NodeSettingsViewModel
{
    readonly GraphSession _session;

    public MidiResetSettingsViewModel(GraphSession session, NodeModel model, Action<Guid> onUpdated) : base(session, model, onUpdated)
    {
        _session = session;
        Load(() => SelectedKind = MidiResetNode.Kinds[MidiResetNode.SelectedIndex(Current)]);
        ShowDeviceId();
        CanSend = session.IsRunning;
        StatusText = CanSend ? "" : Strings.Common_EngineStoppedCannotSend;
    }

    public IReadOnlyList<MidiResetKind> Kinds => MidiResetNode.Kinds;

    [ObservableProperty]
    public partial MidiResetKind? SelectedKind { get; set; }

    /// <summary>デバイス ID の入力欄 (16 進数)。正しい値のときだけ保存する。</summary>
    [ObservableProperty]
    public partial string DeviceIdText { get; set; } = "";

    /// <summary>入力欄が正しくないときの案内。正しければ空。</summary>
    [ObservableProperty]
    public partial string DeviceIdError { get; set; } = "";

    /// <summary>送るバイト列 (16 進数)。</summary>
    [ObservableProperty]
    public partial string Preview { get; set; } = "";

    [ObservableProperty]
    public partial string StatusText { get; set; } = "";

    /// <summary>エンジンが動いているときだけ送れる (止まっている間の要求は、開始時に捨てるため)。</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SendCommand))]
    public partial bool CanSend { get; set; }

    int KindIndex => SelectedKind == null ? 0 : MidiResetNode.IndexOf(SelectedKind.Id);

    byte SavedDeviceId => MidiResetNode.DeviceIdOf(Current, KindIndex);

    partial void OnSelectedKindChanged(MidiResetKind? value)
    {
        if (value == null) return;
        Commit(s => s["reset"] = value.Id);
        // デバイス ID は種類ごとに覚えているので、切り替えた種類のものを出す
        ShowDeviceId();
        StatusText = "";
    }

    partial void OnDeviceIdTextChanged(string value)
    {
        if (IsLoading) return;
        if (!MidiResetNode.TryParseDeviceId(value, out var id))
        {
            DeviceIdError = Strings.Settings_MidiReset_DeviceIdError;
            return;
        }
        DeviceIdError = "";
        SaveDeviceId(id);
    }

    void ShowDeviceId()
    {
        Load(() => DeviceIdText = MidiResetNode.FormatDeviceId(SavedDeviceId));
        DeviceIdError = "";
        UpdatePreview();
    }

    void SaveDeviceId(byte id)
    {
        var kind = MidiResetNode.Kinds[KindIndex];
        if (id != SavedDeviceId)
        {
            Commit(s =>
            {
                var ids = s["deviceIds"] as JsonObject ?? [];
                s["deviceIds"] = ids;
                // 既定値は残さない (既定を変えたときに追従できるように)
                if (id == kind.DefaultDeviceId) ids.Remove(kind.Id);
                else ids[kind.Id] = (int)id;
                if (ids.Count == 0) s.Remove("deviceIds");
            });
        }
        // 「7f」などの書き方を、決まった形に直して出す
        var text = MidiResetNode.FormatDeviceId(id);
        if (DeviceIdText != text) Load(() => DeviceIdText = text);
        UpdatePreview();
    }

    void UpdatePreview()
    {
        var data = MidiResetNode.Build(KindIndex, SavedDeviceId);
        Preview = SysExInfo.Hex(data, data.Length);
    }

    [CommunityToolkit.Mvvm.Input.RelayCommand]
    void ResetDeviceId()
    {
        DeviceIdError = "";
        SaveDeviceId(MidiResetNode.Kinds[KindIndex].DefaultDeviceId);
    }

    [CommunityToolkit.Mvvm.Input.RelayCommand(CanExecute = nameof(CanSend))]
    void Send()
    {
        var kind = MidiResetNode.Kinds[KindIndex];
        // ノードは作り直されることがあるので、そのつど探す
        if (!_session.IsRunning || _session.GetNode(Model.Id) is not MidiResetNode node)
            StatusText = Strings.Common_EngineStoppedCannotSend;
        else if (!node.Send(KindIndex, SavedDeviceId))
            StatusText = Strings.Settings_MidiReset_QueueFull;
        else
            StatusText = string.Format(Strings.Settings_MidiReset_Sent, kind.Label);
    }

    public override void Refresh()
    {
        var running = _session.IsRunning;
        if (CanSend == running) return;
        CanSend = running;
        StatusText = running ? "" : Strings.Common_EngineStoppedCannotSend;
    }
}

/// <summary>MIDI の道具の設定欄で使う、共通の選択肢と表示。</summary>
public static class MidiToolChoices
{
    /// <summary>チャンネルの選択肢 (0 = すべて)。</summary>
    public static IReadOnlyList<ApiItem<int>> Channels { get; } =
        [new(0, Strings.Common_All), .. Enumerable.Range(1, 16).Select(c => new ApiItem<int>(c, c.ToString()))];

    /// <summary>MIDI のノート番号の名前 (60 = C4)。</summary>
    public static string NoteName(int note)
    {
        string[] names = ["C", "C#", "D", "D#", "E", "F", "F#", "G", "G#", "A", "A#", "B"];
        return $"{names[note % 12]}{note / 12 - 1}";
    }
}

/// <summary>トランスポーズの設定欄。</summary>
public sealed partial class MidiTransposeSettingsViewModel : NodeSettingsViewModel
{
    public MidiTransposeSettingsViewModel(GraphSession session, NodeModel model, Action<Guid> onUpdated) : base(session, model, onUpdated)
    {
        Load(() =>
        {
            Semitones = Math.Clamp(NodeSettings.GetInt(Current, "semitones", 0), -48, 48);
            SelectedChannel = MidiToolChoices.Channels.First(c => c.Api == Math.Clamp(NodeSettings.GetInt(Current, "channel", 0), 0, 16));
            SkipDrums = NodeSettings.GetBool(Current, "skipDrums", true);
            SelectedDrumChannel = DrumChannelChoices.First(c => c.Api == Math.Clamp(NodeSettings.GetInt(Current, "drumChannel", 10), 1, 16));
        });
    }

    public IReadOnlyList<ApiItem<int>> ChannelChoices => MidiToolChoices.Channels;

    [ObservableProperty]
    public partial int Semitones { get; set; }

    [ObservableProperty]
    public partial ApiItem<int>? SelectedChannel { get; set; }

    [ObservableProperty]
    public partial bool SkipDrums { get; set; }

    public IReadOnlyList<ApiItem<int>> DrumChannelChoices { get; } =
        Enumerable.Range(1, 16).Select(c => new ApiItem<int>(c, c.ToString())).ToArray();

    [ObservableProperty]
    public partial ApiItem<int>? SelectedDrumChannel { get; set; }

    partial void OnSelectedDrumChannelChanged(ApiItem<int>? value) => Commit(s => s["drumChannel"] = value?.Api ?? 10);

    partial void OnSemitonesChanged(int value) => Commit(s => s["semitones"] = value);

    partial void OnSelectedChannelChanged(ApiItem<int>? value) => Commit(s => s["channel"] = value?.Api ?? 0);

    partial void OnSkipDrumsChanged(bool value) => Commit(s => s["skipDrums"] = value);
}

/// <summary>ベロシティの設定欄。</summary>
public sealed partial class MidiVelocitySettingsViewModel : NodeSettingsViewModel
{
    public MidiVelocitySettingsViewModel(GraphSession session, NodeModel model, Action<Guid> onUpdated) : base(session, model, onUpdated)
    {
        Load(() =>
        {
            Curve = Math.Clamp(NodeSettings.GetDouble(Current, "curve", 1.0), 0.25, 4.0);
            FixedVelocity = Math.Clamp(NodeSettings.GetInt(Current, "fixedVelocity", 0), 0, 127);
            Minimum = Math.Clamp(NodeSettings.GetInt(Current, "min", 1), 1, 127);
            Maximum = Math.Clamp(NodeSettings.GetInt(Current, "max", 127), 1, 127);
            SelectedChannel = MidiToolChoices.Channels.First(c => c.Api == Math.Clamp(NodeSettings.GetInt(Current, "channel", 0), 0, 16));
        });
    }

    public IReadOnlyList<ApiItem<int>> ChannelChoices => MidiToolChoices.Channels;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CurveText))]
    public partial double Curve { get; set; }

    /// <summary>曲線の説明 (1 より大きいと弱く、小さいと強くなる)。</summary>
    public string CurveText => Curve switch
    {
        > 1.005 => string.Format(Strings.Settings_Velocity_CurveSoft, Curve),
        < 0.995 => string.Format(Strings.Settings_Velocity_CurveHard, Curve),
        _ => Strings.Settings_Velocity_CurveLinear,
    };

    [ObservableProperty]
    public partial int FixedVelocity { get; set; }

    [ObservableProperty]
    public partial int Minimum { get; set; }

    [ObservableProperty]
    public partial int Maximum { get; set; }

    [ObservableProperty]
    public partial ApiItem<int>? SelectedChannel { get; set; }

    partial void OnCurveChanged(double value) => Commit(s => s["curve"] = Math.Round(value, 2));

    partial void OnFixedVelocityChanged(int value) => Commit(s => s["fixedVelocity"] = value);

    partial void OnMinimumChanged(int value) => Commit(s => s["min"] = value);

    partial void OnMaximumChanged(int value) => Commit(s => s["max"] = value);

    partial void OnSelectedChannelChanged(ApiItem<int>? value) => Commit(s => s["channel"] = value?.Api ?? 0);
}

/// <summary>鍵盤の振り分けの設定欄。</summary>
public sealed partial class MidiSplitSettingsViewModel : NodeSettingsViewModel
{
    public MidiSplitSettingsViewModel(GraphSession session, NodeModel model, Action<Guid> onUpdated) : base(session, model, onUpdated)
    {
        Load(() => SplitNote = Math.Clamp(NodeSettings.GetInt(Current, "splitNote", 60), 0, 127));
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SplitText))]
    public partial int SplitNote { get; set; }

    public string SplitText => string.Format(Strings.Settings_Split_PointFormat, MidiToolChoices.NoteName(SplitNote), SplitNote);

    partial void OnSplitNoteChanged(int value) => Commit(s => s["splitNote"] = value);
}

/// <summary>CC 変換の設定欄。</summary>
public sealed partial class MidiCcSettingsViewModel : NodeSettingsViewModel
{
    public MidiCcSettingsViewModel(GraphSession session, NodeModel model, Action<Guid> onUpdated) : base(session, model, onUpdated)
    {
        Load(() =>
        {
            Source = Math.Clamp(NodeSettings.GetInt(Current, "source", 1), 0, 127);
            Target = Math.Clamp(NodeSettings.GetInt(Current, "target", 1), 0, 127);
            OutMin = Math.Clamp(NodeSettings.GetInt(Current, "outMin", 0), 0, 127);
            OutMax = Math.Clamp(NodeSettings.GetInt(Current, "outMax", 127), 0, 127);
            Drop = NodeSettings.GetBool(Current, "drop", false);
            PassOthers = NodeSettings.GetBool(Current, "passOthers", true);
            SelectedChannel = MidiToolChoices.Channels.First(c => c.Api == Math.Clamp(NodeSettings.GetInt(Current, "channel", 0), 0, 16));
        });
    }

    public IReadOnlyList<ApiItem<int>> ChannelChoices => MidiToolChoices.Channels;

    [ObservableProperty]
    public partial int Source { get; set; }

    [ObservableProperty]
    public partial int Target { get; set; }

    [ObservableProperty]
    public partial int OutMin { get; set; }

    [ObservableProperty]
    public partial int OutMax { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanConvert))]
    public partial bool Drop { get; set; }

    /// <summary>変換する (捨てない) とき、変換先と値の範囲を決められる。</summary>
    public bool CanConvert => !Drop;

    [ObservableProperty]
    public partial bool PassOthers { get; set; }

    [ObservableProperty]
    public partial ApiItem<int>? SelectedChannel { get; set; }

    partial void OnSourceChanged(int value) => Commit(s => s["source"] = Math.Clamp(value, 0, 127));

    partial void OnTargetChanged(int value) => Commit(s => s["target"] = Math.Clamp(value, 0, 127));

    partial void OnOutMinChanged(int value) => Commit(s => s["outMin"] = Math.Clamp(value, 0, 127));

    partial void OnOutMaxChanged(int value) => Commit(s => s["outMax"] = Math.Clamp(value, 0, 127));

    partial void OnDropChanged(bool value) => Commit(s => s["drop"] = value);

    partial void OnPassOthersChanged(bool value) => Commit(s => s["passOthers"] = value);

    partial void OnSelectedChannelChanged(ApiItem<int>? value) => Commit(s => s["channel"] = value?.Api ?? 0);
}

/// <summary>アルペジエーターの設定欄。</summary>
public sealed partial class MidiArpeggiatorSettingsViewModel : NodeSettingsViewModel
{
    public MidiArpeggiatorSettingsViewModel(GraphSession session, NodeModel model, Action<Guid> onUpdated) : base(session, model, onUpdated)
    {
        RateChoices = [.. MidiArpeggiatorNode.RateNames.Select((name, i) => new ApiItem<int>(i, name))];
        PatternChoices = [.. MidiArpeggiatorNode.PatternNames.Select((name, i) => new ApiItem<int>(i, name))];
        Load(() =>
        {
            SelectedRate = RateChoices.First(r => r.Api == Math.Clamp(NodeSettings.GetInt(Current, "rate", 3), 0, RateChoices.Count - 1));
            SelectedPattern = PatternChoices.First(p => p.Api == Math.Clamp(NodeSettings.GetInt(Current, "pattern", 0), 0, PatternChoices.Count - 1));
            Octaves = Math.Clamp(NodeSettings.GetInt(Current, "octaves", 1), 1, 4);
            Gate = Math.Clamp(NodeSettings.GetDouble(Current, "gate", 80), 10, 100);
            Latch = NodeSettings.GetBool(Current, "latch", false);
            SelectedChannel = MidiToolChoices.Channels.First(c => c.Api == Math.Clamp(NodeSettings.GetInt(Current, "channel", 0), 0, 16));
        });
    }

    public IReadOnlyList<ApiItem<int>> RateChoices { get; }

    public IReadOnlyList<ApiItem<int>> PatternChoices { get; }

    public IReadOnlyList<ApiItem<int>> ChannelChoices => MidiToolChoices.Channels;

    public IReadOnlyList<int> OctaveChoices { get; } = [1, 2, 3, 4];

    [ObservableProperty]
    public partial ApiItem<int>? SelectedRate { get; set; }

    [ObservableProperty]
    public partial ApiItem<int>? SelectedPattern { get; set; }

    [ObservableProperty]
    public partial int Octaves { get; set; }

    [ObservableProperty]
    public partial double Gate { get; set; }

    [ObservableProperty]
    public partial bool Latch { get; set; }

    [ObservableProperty]
    public partial ApiItem<int>? SelectedChannel { get; set; }

    partial void OnSelectedRateChanged(ApiItem<int>? value) => Commit(s => s["rate"] = value?.Api ?? 3);

    partial void OnSelectedPatternChanged(ApiItem<int>? value) => Commit(s => s["pattern"] = value?.Api ?? 0);

    partial void OnOctavesChanged(int value) => Commit(s => s["octaves"] = value);

    partial void OnGateChanged(double value) => Commit(s => s["gate"] = Math.Round(value));

    partial void OnLatchChanged(bool value) => Commit(s => s["latch"] = value);

    partial void OnSelectedChannelChanged(ApiItem<int>? value) => Commit(s => s["channel"] = value?.Api ?? 0);
}
