// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Tumiki.Audio.Devices;
using Tumiki.Audio.Session;
using Tumiki.Core.Devices;
using Tumiki.Core.Project;
using Tumiki.Resources;

namespace Tumiki.ViewModels;

/// <summary>操作の対象に選べるノード。</summary>
public sealed record NodeChoice(Guid Id, string Name);

/// <summary>MIDI の割り当て 1 行。</summary>
public sealed partial class ControlBindingViewModel : ObservableObject
{
    readonly Action<ControlBindingViewModel> _remove;
    readonly Action<ControlBindingViewModel> _learn;

    public ControlBindingViewModel(ControlBinding binding, IReadOnlyList<DeviceItem<MidiDeviceRef>> devices, IReadOnlyList<NodeChoice> nodes,
        Action<ControlBindingViewModel> remove, Action<ControlBindingViewModel> learn)
    {
        _remove = remove;
        _learn = learn;
        Devices = [.. devices];
        // 今は見つからない (つないでいない) デバイスも、設定から消さないよう、一覧に残す
        if (binding.Device is { } d && !Devices.Any(i => i.Ref?.Api == d.Api && i.Ref?.Id == d.Id))
            Devices.Add(new DeviceItem<MidiDeviceRef>(d, string.Format(Strings.Common_NotFoundSuffix, d.Name)));
        Nodes = [.. nodes];
        if (binding.NodeId is { } id && !Nodes.Any(n => n.Id == id)) Nodes.Add(new NodeChoice(id, Strings.Common_NotFoundItem));

        SelectedDevice = Devices.FirstOrDefault(i => i.Ref?.Api == binding.Device?.Api && i.Ref?.Id == binding.Device?.Id) ?? Devices.FirstOrDefault();
        SelectedChannel = Channels.First(c => c.Api == Math.Clamp(binding.Channel, 0, 16));
        SelectedSource = Sources.First(s => s.Api == binding.Source);
        SelectedKind = Kinds.First(k => k.Api == binding.Kind);
        SelectedNode = Nodes.FirstOrDefault(n => n.Id == binding.NodeId) ?? Nodes.FirstOrDefault();
        Number = Math.Clamp(binding.Number, 0, 127);
        Min = binding.Min;
        Max = binding.Max;
        Toggle = binding.Toggle;
        PatchIndex = Math.Max(0, binding.PatchIndex);
    }

    public ObservableCollection<DeviceItem<MidiDeviceRef>> Devices { get; }

    public ObservableCollection<NodeChoice> Nodes { get; }

    public IReadOnlyList<ApiItem<int>> Channels { get; } =
        [new(0, Strings.Common_All), .. Enumerable.Range(1, 16).Select(c => new ApiItem<int>(c, c.ToString()))];

    public IReadOnlyList<ApiItem<ControlSource>> Sources { get; } = [new(ControlSource.Cc, "CC"), new(ControlSource.Note, Strings.External_SourceNote)];

    public IReadOnlyList<ApiItem<ControlKind>> Kinds { get; } =
    [
        new(ControlKind.Mute, Strings.External_Mute),
        new(ControlKind.Bypass, Strings.External_Bypass),
        new(ControlKind.Gain, Strings.External_Gain),
        new(ControlKind.TransportToggle, Strings.External_TransportToggle),
        new(ControlKind.TransportPlay, Strings.External_Play),
        new(ControlKind.TransportStop, Strings.External_Stop),
        new(ControlKind.Tempo, Strings.External_Tempo),
        new(ControlKind.Panic, Strings.External_Panic),
        new(ControlKind.Patch, Strings.External_Patch),
        new(ControlKind.PatchNext, Strings.External_PatchNext),
        new(ControlKind.PatchPrevious, Strings.External_PatchPrevious),
    ];

    [ObservableProperty]
    public partial DeviceItem<MidiDeviceRef>? SelectedDevice { get; set; }

    [ObservableProperty]
    public partial ApiItem<int> SelectedChannel { get; set; }

    [ObservableProperty]
    public partial ApiItem<ControlSource> SelectedSource { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NeedsNode), nameof(NeedsRange), nameof(NeedsToggle), nameof(NeedsPatch), nameof(RangeLabel))]
    public partial ApiItem<ControlKind> SelectedKind { get; set; }

    [ObservableProperty]
    public partial NodeChoice? SelectedNode { get; set; }

    [ObservableProperty]
    public partial int Number { get; set; }

    [ObservableProperty]
    public partial double Min { get; set; }

    [ObservableProperty]
    public partial double Max { get; set; }

    [ObservableProperty]
    public partial bool Toggle { get; set; }

    [ObservableProperty]
    public partial int PatchIndex { get; set; }

    [ObservableProperty]
    public partial bool IsLearning { get; set; }

    public bool NeedsNode => SelectedKind.Api is ControlKind.Mute or ControlKind.Bypass or ControlKind.Gain;

    public bool NeedsRange => SelectedKind.Api is ControlKind.Gain or ControlKind.Tempo;

    public bool NeedsToggle => SelectedKind.Api is ControlKind.Mute or ControlKind.Bypass;

    public bool NeedsPatch => SelectedKind.Api == ControlKind.Patch;

    public string RangeLabel => SelectedKind.Api == ControlKind.Gain ? Strings.External_RangeDb : Strings.External_RangeBpm;

    partial void OnSelectedKindChanged(ApiItem<ControlKind> value)
    {
        // 種類を変えたときは、範囲の既定を入れ直す (ゲイン: −60〜0 dB、テンポ: 60〜200 BPM)
        if (value.Api == ControlKind.Gain) (Min, Max) = (-60, 0);
        else if (value.Api == ControlKind.Tempo) (Min, Max) = (60, 200);
    }

    [RelayCommand]
    void Remove() => _remove(this);

    [RelayCommand]
    void Learn() => _learn(this);

    public ControlBinding ToBinding() => new()
    {
        Device = SelectedDevice?.Ref,
        Channel = SelectedChannel.Api,
        Source = SelectedSource.Api,
        Number = Math.Clamp(Number, 0, 127),
        Kind = SelectedKind.Api,
        NodeId = NeedsNode ? SelectedNode?.Id : null,
        Min = Min,
        Max = Max,
        Toggle = Toggle,
        PatchIndex = Math.Max(0, PatchIndex),
    };
}

/// <summary>外部操作の窓 (OSC と MIDI の割り当て)。OK で反映する。ラーンは、デバイスを開いてもらうため、その場で設定を反映する (キャンセルで元に戻す)。</summary>
public sealed partial class ExternalControlViewModel : ObservableObject
{
    readonly GraphSession _session;
    readonly ControlSettings _original;
    readonly IReadOnlyList<DeviceItem<MidiDeviceRef>> _devices;
    readonly IReadOnlyList<NodeChoice> _nodes;
    ControlBindingViewModel? _learning;

    public ExternalControlViewModel(GraphSession session)
    {
        _session = session;
        _original = session.Control;
        _nodes = [.. session.Graph.Nodes.Select(n => new NodeChoice(n.Id, n.Name))];
        // すべての API の入力を、まとめて並べる (同じ機器が WinMM と WinRT の両方に出ることがあるので、API も書く)
        _devices =
        [
            .. MidiDeviceCatalog.Apis.SelectMany(api => MidiDeviceCatalog.GetInputs(api).Select(d => new DeviceItem<MidiDeviceRef>(d.Ref, $"{d.Ref.Name} ({ApiLabels.Of(api)})"))),
        ];
        OscEnabled = _original.OscEnabled;
        OscAllowRemote = _original.OscAllowRemote;
        OscPortText = _original.OscPort.ToString();
        foreach (var b in _original.Bindings) Bindings.Add(NewRow(b));
        RefreshStatus();
    }

    public ObservableCollection<ControlBindingViewModel> Bindings { get; } = [];

    [ObservableProperty]
    public partial bool OscEnabled { get; set; }

    /// <summary>ネットワークの、ほかの機器 (タブレットなど) からも受け取る。外しておくと、このパソコンの中のアプリからだけ。</summary>
    [ObservableProperty]
    public partial bool OscAllowRemote { get; set; }

    [ObservableProperty]
    public partial string OscPortText { get; set; } = "9000";

    [ObservableProperty]
    public partial string OscStatus { get; set; } = "";

    [ObservableProperty]
    public partial string Message { get; set; } = "";

    /// <summary>ラーンのために、設定を反映した (キャンセルなら、元に戻す必要がある)。</summary>
    public bool AppliedForLearn { get; private set; }

    public bool HasNoBindings => Bindings.Count == 0;

    ControlBindingViewModel NewRow(ControlBinding b) => new(b, _devices, _nodes, Remove, Learn);

    [RelayCommand]
    void AddBinding()
    {
        var row = NewRow(new ControlBinding { Device = _devices.FirstOrDefault()?.Ref, Min = 0, Max = 1 });
        Bindings.Add(row);
        OnPropertyChanged(nameof(HasNoBindings));
    }

    void Remove(ControlBindingViewModel row)
    {
        if (ReferenceEquals(_learning, row)) CancelLearn();
        Bindings.Remove(row);
        OnPropertyChanged(nameof(HasNoBindings));
    }

    void Learn(ControlBindingViewModel row)
    {
        if (row.IsLearning)
        {
            CancelLearn();
            return;
        }
        if (row.SelectedDevice?.Ref == null)
        {
            Message = Strings.External_LearnNeedsDevice;
            return;
        }
        if (!_session.IsRunning)
        {
            Message = Strings.External_LearnNeedsEngine;
            return;
        }
        CancelLearn();
        // 選んだデバイスを開いてもらうため、いまの設定を反映する (キャンセルすると、元に戻す)
        _session.SetControl(ToSettings());
        AppliedForLearn = true;
        _learning = row;
        row.IsLearning = true;
        Message = Strings.External_Learning;
        _session.ExternalControl.BeginLearn((_, channel, source, number) =>
        {
            row.SelectedChannel = row.Channels.First(c => c.Api == channel);
            row.SelectedSource = row.Sources.First(s => s.Api == source);
            row.Number = number;
            row.IsLearning = false;
            _learning = null;
            Message = string.Format(source == ControlSource.Cc ? Strings.External_LearnedCc : Strings.External_LearnedNote, channel, number);
        });
    }

    /// <summary>ラーンを止める (窓を閉じるとき、別の行をラーンするとき)。</summary>
    public void CancelLearn()
    {
        _session.ExternalControl.CancelLearn();
        if (_learning != null) _learning.IsLearning = false;
        _learning = null;
    }

    /// <summary>OSC の状態の説明 (いま、実際に受け取れているか)。</summary>
    public void RefreshStatus()
    {
        var hub = _session.ExternalControl;
        OscStatus = hub.OscError
            ?? (hub.OscListening
                ? string.Format(hub.OscLoopbackOnly ? Strings.External_OscReceivingLocal : Strings.External_OscReceivingRemote, hub.OscActivePort, hub.LastOscAddress ?? Strings.External_OscNoneYet)
                : Strings.External_OscNotReceiving);
    }

    public ControlSettings ToSettings() => new()
    {
        OscEnabled = OscEnabled,
        OscAllowRemote = OscAllowRemote,
        OscPort = int.TryParse(OscPortText, out var port) && port is >= 1 and <= 65535 ? port : _original.OscPort,
        Bindings = [.. Bindings.Select(b => b.ToBinding())],
    };
}
