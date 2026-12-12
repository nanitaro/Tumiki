// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using Tumiki.Audio.Devices;
using Tumiki.Core.Devices;
using Tumiki.Core.Project;
using Tumiki.Resources;

namespace Tumiki.ViewModels;

/// <summary>MIDI クロックの送り先の候補 1 つ (チェックで選ぶ)。</summary>
public sealed partial class ClockOutputItem(MidiDeviceRef device, string label) : ObservableObject
{
    public MidiDeviceRef Device { get; } = device;

    public string Label { get; } = label;

    [ObservableProperty]
    public partial bool IsSelected { get; set; }
}

/// <summary>MIDI クロックの同期 (送出と追従) の設定。</summary>
public sealed partial class MidiSyncViewModel : ObservableObject
{
    public MidiSyncViewModel(SyncSettings settings)
    {
        // 送り先は、すべての API の出力をまとめて並べる (同じ機器が WinMM と WinRT の両方に出ることがあるので、API も書く)
        foreach (var api in MidiDeviceCatalog.Apis)
        {
            foreach (var d in MidiDeviceCatalog.GetOutputs(api))
            {
                var item = new ClockOutputItem(d.Ref, $"{d.Ref.Name} ({ApiLabels.Of(api)})")
                {
                    IsSelected = settings.ClockOutputs.Any(o => o.Api == d.Ref.Api && o.Id == d.Ref.Id),
                };
                Outputs.Add(item);
            }
        }
        // 今は見つからない (つないでいない) 送り先も、設定から消さないよう、一覧に残す
        foreach (var missing in settings.ClockOutputs.Where(o => !Outputs.Any(i => i.Device.Api == o.Api && i.Device.Id == o.Id)))
            Outputs.Add(new ClockOutputItem(missing, string.Format(Strings.Common_NotFoundSuffix, missing.Name)) { IsSelected = true });

        SendSongPosition = settings.SendSongPosition;
        ClockWhileStopped = settings.ClockWhileStopped;
        FollowStartStop = settings.FollowStartStop;

        Apis = MidiDeviceCatalog.Apis.Select(a => new ApiItem<MidiApi>(a, ApiLabels.Of(a))).ToList();
        SelectedApi = Apis.FirstOrDefault(a => a.Api == settings.ClockInput?.Api) ?? Apis[0];
        SelectedInput = Inputs.FirstOrDefault(d => d.Ref?.Id == settings.ClockInput?.Id && d.Ref?.Api == settings.ClockInput?.Api) ?? Inputs.FirstOrDefault();
    }

    public ObservableCollection<ClockOutputItem> Outputs { get; } = [];

    public bool HasNoOutputs => Outputs.Count == 0;

    [ObservableProperty]
    public partial bool SendSongPosition { get; set; }

    [ObservableProperty]
    public partial bool ClockWhileStopped { get; set; }

    public IReadOnlyList<ApiItem<MidiApi>> Apis { get; }

    public ObservableCollection<DeviceItem<MidiDeviceRef>> Inputs { get; } = [];

    [ObservableProperty]
    public partial ApiItem<MidiApi>? SelectedApi { get; set; }

    [ObservableProperty]
    public partial DeviceItem<MidiDeviceRef>? SelectedInput { get; set; }

    [ObservableProperty]
    public partial bool FollowStartStop { get; set; }

    partial void OnSelectedApiChanged(ApiItem<MidiApi>? value)
    {
        Inputs.Clear();
        Inputs.Add(new DeviceItem<MidiDeviceRef>(null, Strings.MidiSync_NoFollow));
        if (value == null) return;
        foreach (var d in MidiDeviceCatalog.GetInputs(value.Api)) Inputs.Add(new DeviceItem<MidiDeviceRef>(d.Ref, d.Ref.Name));
        SelectedInput = Inputs.FirstOrDefault();
    }

    public SyncSettings ToSettings() => new()
    {
        ClockOutputs = [.. Outputs.Where(o => o.IsSelected).Select(o => o.Device)],
        SendSongPosition = SendSongPosition,
        ClockWhileStopped = ClockWhileStopped,
        ClockInput = SelectedInput?.Ref,
        FollowStartStop = FollowStartStop,
    };
}
