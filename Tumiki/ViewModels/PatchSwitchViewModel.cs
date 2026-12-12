// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using Tumiki.Audio.Devices;
using Tumiki.Core.Devices;
using Tumiki.Core.Project;
using Tumiki.Resources;

namespace Tumiki.ViewModels;

/// <summary>MIDI のプログラムチェンジでパッチを切り替える設定。</summary>
public sealed partial class PatchSwitchViewModel : ObservableObject
{
    public PatchSwitchViewModel(PatchSwitchSettings settings)
    {
        Apis = MidiDeviceCatalog.Apis.Select(a => new ApiItem<MidiApi>(a, ApiLabels.Of(a))).ToList();
        ChannelChoices = [new(0, Strings.Common_All), .. Enumerable.Range(1, 16).Select(c => new ApiItem<int>(c, c.ToString()))];
        Enabled = settings.Enabled;
        SelectedApi = Apis.FirstOrDefault(a => a.Api == settings.Device?.Api) ?? Apis[0];
        SelectedDevice = Devices.FirstOrDefault(d => d.Ref?.Id == settings.Device?.Id && d.Ref?.Api == settings.Device?.Api) ?? Devices.FirstOrDefault();
        SelectedChannel = ChannelChoices.FirstOrDefault(c => c.Api == settings.Channel) ?? ChannelChoices[0];
        FadeMs = settings.FadeMs;
        _wrapAround = settings.WrapAround;
    }

    // この窓では変えない項目 (セットリストの窓で変える)。OK を押したとき、既定に戻さないよう、受け取った値をそのまま返す
    readonly bool _wrapAround;

    /// <summary>切り替えのときの、出力のフェードの長さ (ミリ秒。0 でフェードなし)。</summary>
    [ObservableProperty]
    public partial int FadeMs { get; set; }

    public IReadOnlyList<ApiItem<MidiApi>> Apis { get; }

    public IReadOnlyList<ApiItem<int>> ChannelChoices { get; }

    public ObservableCollection<DeviceItem<Core.Devices.MidiDeviceRef>> Devices { get; } = [];

    [ObservableProperty]
    public partial bool Enabled { get; set; }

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
        foreach (var d in MidiDeviceCatalog.GetInputs(value.Api)) Devices.Add(new DeviceItem<MidiDeviceRef>(d.Ref, d.Ref.Name));
        SelectedDevice = Devices.FirstOrDefault();
    }

    public PatchSwitchSettings ToSettings() => new()
    {
        Enabled = Enabled && SelectedDevice?.Ref != null,
        Device = SelectedDevice?.Ref,
        Channel = SelectedChannel?.Api ?? 0,
        FadeMs = Math.Clamp(FadeMs, 0, 500),
        WrapAround = _wrapAround,
    };
}
