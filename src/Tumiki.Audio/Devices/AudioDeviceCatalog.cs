// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using NAudio.CoreAudioApi;
using NAudio.Wave;
using Tumiki.Core.Devices;

namespace Tumiki.Audio.Devices;

/// <summary>デバイスの一覧に出す情報。Channels が 0 なら開くまでわからない (ASIO)。</summary>
public sealed record AudioDeviceInfo(AudioDeviceRef Ref, int Channels);

/// <summary>サウンド API ごとにデバイスを列挙する。</summary>
public static class AudioDeviceCatalog
{
    public static IReadOnlyList<AudioApi> OutputApis { get; } =
        [AudioApi.WasapiShared, AudioApi.WasapiExclusive, AudioApi.Asio, AudioApi.DirectSound, AudioApi.WinMM];

    public static IReadOnlyList<AudioApi> InputApis { get; } =
        [AudioApi.WasapiShared, AudioApi.WasapiExclusive, AudioApi.WasapiLoopback, AudioApi.WasapiProcessLoopback, AudioApi.Asio, AudioApi.WinMM];

    public static IReadOnlyList<AudioDeviceInfo> GetOutputs(AudioApi api) => Safe(() => api switch
    {
        AudioApi.WinMM => Enumerable.Range(0, WaveOut.DeviceCount).Select(i =>
        {
            var caps = WaveOut.GetCapabilities(i);
            return new AudioDeviceInfo(new AudioDeviceRef(api, caps.ProductName, caps.ProductName), caps.Channels);
        }).ToList(),
        AudioApi.DirectSound => DirectSoundOut.Devices
            .Select(d => new AudioDeviceInfo(new AudioDeviceRef(api, d.Guid.ToString(), d.Description), 2)).ToList(),
        AudioApi.WasapiShared or AudioApi.WasapiExclusive => Wasapi(DataFlow.Render, api),
        AudioApi.Asio => Asio(),
        _ => [],
    });

    public static IReadOnlyList<AudioDeviceInfo> GetInputs(AudioApi api) => Safe(() => api switch
    {
        AudioApi.WinMM => Enumerable.Range(0, WaveIn.DeviceCount).Select(i =>
        {
            var caps = WaveIn.GetCapabilities(i);
            return new AudioDeviceInfo(new AudioDeviceRef(api, caps.ProductName, caps.ProductName), caps.Channels);
        }).ToList(),
        AudioApi.WasapiShared or AudioApi.WasapiExclusive => Wasapi(DataFlow.Capture, api),
        AudioApi.WasapiLoopback => Wasapi(DataFlow.Render, api),
        AudioApi.Asio => Asio(),
        _ => [],
    });

    /// <summary>既定の出力 (WASAPI 共有モードの既定デバイス)。</summary>
    public static AudioDeviceRef? DefaultOutput()
    {
        try
        {
            using var enumerator = new MMDeviceEnumerator();
            var device = enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
            return new AudioDeviceRef(AudioApi.WasapiShared, device.ID, device.FriendlyName);
        }
        catch
        {
            return null;
        }
    }

    static List<AudioDeviceInfo> Wasapi(DataFlow flow, AudioApi api)
    {
        using var enumerator = new MMDeviceEnumerator();
        return enumerator.EnumerateAudioEndPoints(flow, DeviceState.Active)
            .Select(d => new AudioDeviceInfo(new AudioDeviceRef(api, d.ID, d.FriendlyName), WasapiDevices.MixChannels(d))).ToList();
    }

    static List<AudioDeviceInfo> Asio() =>
        AsioDevice.GetDriverNames().Select(n => new AudioDeviceInfo(new AudioDeviceRef(AudioApi.Asio, n, n), 0)).ToList();

    static IReadOnlyList<AudioDeviceInfo> Safe(Func<IReadOnlyList<AudioDeviceInfo>> f)
    {
        try { return f(); }
        catch { return []; }
    }
}
