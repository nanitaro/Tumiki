// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using Tumiki.Audio.Nodes;
using Tumiki.Audio.Session;
using Tumiki.Core.Graph;
using Tumiki.Audio.Devices;
using Tumiki.Core.Devices;
using Tumiki.Resources;

namespace Tumiki.ViewModels;

/// <summary>MIDI 入力・出力ノードの設定。</summary>
public sealed partial class MidiIoSettingsViewModel : NodeSettingsViewModel
{
    readonly GraphSession _session;

    public MidiIoSettingsViewModel(GraphSession session, NodeModel model, Action<Guid> onUpdated, bool isOutput)
        : base(session, model, onUpdated)
    {
        _session = session;
        IsOutput = isOutput;
        Apis = MidiDeviceCatalog.Apis.Select(a => new ApiItem<MidiApi>(a, ApiLabels.Of(a))).ToList();
        ChannelChoices = [new(0, Strings.Common_All), .. Enumerable.Range(1, 16).Select(c => new ApiItem<int>(c, c.ToString()))];
        Load(() =>
        {
            var device = NodeSettings.GetMidiDevice(Current);
            SelectedApi = Apis.FirstOrDefault(a => a.Api == device?.Api) ?? Apis[0];
            SelectedDevice = Devices.FirstOrDefault(d => d.Ref?.Id == device?.Id && d.Ref?.Api == device?.Api)
                ?? (device == null ? Devices.FirstOrDefault() : AddMissing(device));
            var channel = NodeSettings.GetInt(Current, "channel", 0);
            SelectedChannel = ChannelChoices.FirstOrDefault(c => c.Api == channel) ?? ChannelChoices[0];
            SelectedTiming = TimingChoices[MidiInputNode.IsLowLatency(Current) ? 1 : 0];
        });
    }

    public IReadOnlyList<ApiItem<string>> TimingChoices { get; } =
    [
        new(MidiInputNode.TimingStable, Strings.Settings_MidiIo_TimingStable),
        new(MidiInputNode.TimingLowLatency, Strings.Settings_MidiIo_TimingLowLatency),
    ];

    [ObservableProperty]
    public partial ApiItem<string>? SelectedTiming { get; set; }

    /// <summary>選んだタイミングの説明。同じデバイスを、ほかのノードが低遅延で受けているときは、その旨も出す。</summary>
    public string TimingDescription
    {
        get
        {
            if (SelectedTiming?.Api == MidiInputNode.TimingLowLatency)
                return Strings.Settings_MidiIo_LowLatencyHelp;
            var text = Strings.Settings_MidiIo_StableHelp;
            var device = SelectedDevice?.Ref;
            var sharedLowLatency = device != null && _session.Graph.Nodes.Any(n => n.Id != Model.Id && n.TypeId == MidiInputNode.TypeId
                && MidiInputNode.IsLowLatency(n.Settings) && NodeSettings.GetMidiDevice(n.Settings) is { } other
                && other.Api == device.Api && other.Id == device.Id);
            return sharedLowLatency ? text + "\n" + Strings.Settings_MidiIo_SharedLowLatency : text;
        }
    }

    partial void OnSelectedTimingChanged(ApiItem<string>? value)
    {
        OnPropertyChanged(nameof(TimingDescription));
        Commit(s => s["timing"] = value?.Api ?? MidiInputNode.TimingStable);
    }

    public bool IsOutput { get; }

    public bool IsInput => !IsOutput;

    public string Header => IsOutput ? Strings.Settings_MidiIo_HeaderOutput : Strings.Settings_MidiIo_HeaderInput;

    public IReadOnlyList<ApiItem<MidiApi>> Apis { get; }

    public IReadOnlyList<ApiItem<int>> ChannelChoices { get; }

    public ObservableCollection<DeviceItem<MidiDeviceRef>> Devices { get; } = [];

    [ObservableProperty]
    public partial ApiItem<MidiApi>? SelectedApi { get; set; }

    [ObservableProperty]
    public partial DeviceItem<MidiDeviceRef>? SelectedDevice { get; set; }

    [ObservableProperty]
    public partial ApiItem<int>? SelectedChannel { get; set; }

    partial void OnSelectedApiChanged(ApiItem<MidiApi>? value)
    {
        Devices.Clear();
        Devices.Add(new DeviceItem<MidiDeviceRef>(null, Strings.Common_None));
        if (value == null) return;
        var list = IsOutput ? MidiDeviceCatalog.GetOutputs(value.Api) : MidiDeviceCatalog.GetInputs(value.Api);
        foreach (var d in list) Devices.Add(new DeviceItem<MidiDeviceRef>(d.Ref, d.Ref.Name));
    }

    DeviceItem<MidiDeviceRef> AddMissing(MidiDeviceRef device)
    {
        var item = new DeviceItem<MidiDeviceRef>(device, string.Format(Strings.Common_NotFoundSuffix, device.Name));
        Devices.Add(item);
        return item;
    }

    partial void OnSelectedDeviceChanged(DeviceItem<MidiDeviceRef>? value)
    {
        OnPropertyChanged(nameof(TimingDescription));
        Commit(s => NodeSettings.Set(s, "device", value?.Ref));
    }

    partial void OnSelectedChannelChanged(ApiItem<int>? value) => Commit(s => s["channel"] = value?.Api ?? 0);
}
