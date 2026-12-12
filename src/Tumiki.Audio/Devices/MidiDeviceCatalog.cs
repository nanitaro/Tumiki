// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using NAudio.Midi;
using Tumiki.Core.Devices;

namespace Tumiki.Audio.Devices;

public sealed record MidiDeviceInfo(MidiDeviceRef Ref);

/// <summary>MIDI デバイスを列挙する。WinMM は ID にデバイス名を使う (番号は抜き差しで変わるため)。</summary>
public static class MidiDeviceCatalog
{
    public static IReadOnlyList<MidiApi> Apis { get; } = [MidiApi.WinMM, MidiApi.WinRT];

    public static IReadOnlyList<MidiDeviceInfo> GetInputs(MidiApi api) => Safe(() => api switch
    {
        MidiApi.WinMM => Enumerable.Range(0, MidiIn.NumberOfDevices)
            .Select(i => MidiIn.DeviceInfo(i).ProductName)
            .Select(n => new MidiDeviceInfo(new MidiDeviceRef(api, n, n))).ToList(),
        MidiApi.WinRT => Task.Run(WinRTMidiIn.GetDevicesAsync).GetAwaiter().GetResult()
            .Select(d => new MidiDeviceInfo(new MidiDeviceRef(api, d.Id, d.Name))).ToList(),
        _ => [],
    });

    public static IReadOnlyList<MidiDeviceInfo> GetOutputs(MidiApi api) => Safe(() => api switch
    {
        MidiApi.WinMM => Enumerable.Range(0, MidiOut.NumberOfDevices)
            .Select(i => MidiOut.DeviceInfo(i).ProductName)
            .Select(n => new MidiDeviceInfo(new MidiDeviceRef(api, n, n))).ToList(),
        MidiApi.WinRT => Task.Run(WinRTMidiOut.GetDevicesAsync).GetAwaiter().GetResult()
            .Select(d => new MidiDeviceInfo(new MidiDeviceRef(api, d.Id, d.Name))).ToList(),
        _ => [],
    });

    static IReadOnlyList<MidiDeviceInfo> Safe(Func<IReadOnlyList<MidiDeviceInfo>> f)
    {
        try { return f(); }
        catch { return []; }
    }

    internal static int FindWinMMInput(MidiDeviceRef r)
    {
        for (int i = 0; i < MidiIn.NumberOfDevices; i++)
            if (MidiIn.DeviceInfo(i).ProductName == r.Id) return i;
        throw new InvalidOperationException($"MIDI 入力デバイスが見つかりません: {r.Name}");
    }

    internal static int FindWinMMOutput(MidiDeviceRef r)
    {
        for (int i = 0; i < MidiOut.NumberOfDevices; i++)
            if (MidiOut.DeviceInfo(i).ProductName == r.Id) return i;
        throw new InvalidOperationException($"MIDI 出力デバイスが見つかりません: {r.Name}");
    }
}
