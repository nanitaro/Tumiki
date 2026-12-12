// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using NAudio.CoreAudioApi;
using Tumiki.Core.Devices;

namespace Tumiki.Audio.Devices;

internal static class WasapiDevices
{
    /// <summary>デバイスのミックス形式のチャンネル数。取れなければ 2。</summary>
    public static int MixChannels(MMDevice device)
    {
        try
        {
            using var client = device.CreateAudioClient();
            return client.MixFormat.Channels;
        }
        catch
        {
            return 2;
        }
    }

    public static MMDevice Find(AudioDeviceRef r, DataFlow flow)
    {
        var enumerator = new MMDeviceEnumerator();
        try
        {
            return enumerator.GetDevice(r.Id);
        }
        catch
        {
            return enumerator.EnumerateAudioEndPoints(flow, DeviceState.Active).FirstOrDefault(d => d.FriendlyName == r.Name)
                ?? throw new InvalidOperationException($"WASAPI のデバイスが見つかりません: {r.Name}");
        }
    }
}
