// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using NAudio.CoreAudioApi;
using NAudio.Wave;
using Tumiki.Core.Devices;
using Tumiki.Audio.Resources;

namespace Tumiki.Audio.Devices;

public sealed record AudioFormatChoice(int SampleRate, AudioBitDepth BitDepth);

public sealed record AudioOutputCapabilities(IReadOnlyList<AudioFormatChoice> Formats, int PreferredSampleRate, string? Error = null)
{
    public IReadOnlyList<int> SampleRates => Formats.Select(format => format.SampleRate).Distinct().Order().ToArray();

    public IReadOnlyList<AudioBitDepth> GetBitDepths(int sampleRate) =>
        [AudioBitDepth.Auto, .. Formats.Where(format => format.SampleRate == sampleRate).Select(format => format.BitDepth).Distinct().Order()];

    internal static AudioOutputCapabilities Probe(IEnumerable<int> sampleRates, int preferredRate, Func<int, AudioBitDepth, bool> supports)
    {
        var formats = (from rate in sampleRates.Append(preferredRate).Where(rate => rate > 0).Distinct().Order()
                       from depth in Enum.GetValues<AudioBitDepth>().Where(depth => depth != AudioBitDepth.Auto)
                       where supports(rate, depth)
                       select new AudioFormatChoice(rate, depth)).ToArray();
        return new(formats, preferredRate, formats.Length == 0 ? Strings.Devices_NoFormats : null);
    }

    public static AudioOutputCapabilities Query(AudioDeviceRef? device, IEnumerable<int> sampleRates)
    {
        try
        {
            device ??= AudioDeviceCatalog.DefaultOutput() ?? throw new InvalidOperationException("出力デバイスが見つかりません。");
            return device.Api switch
            {
                AudioApi.WasapiShared or AudioApi.WasapiExclusive => QueryWasapi(device, sampleRates),
                AudioApi.Asio => QueryAsio(device, sampleRates),
                AudioApi.WinMM => NativeOutputFormatProbe.QueryWinMM(device, sampleRates),
                AudioApi.DirectSound => NativeOutputFormatProbe.QueryDirectSound(device, sampleRates),
                _ => throw new NotSupportedException($"出力形式を照会できないAPIです: {device.Api}"),
            };
        }
        catch (Exception ex)
        {
            return new([], 48000, string.Format(Strings.Devices_FormatsFailed, ex.Message));
        }
    }

    static AudioOutputCapabilities QueryWasapi(AudioDeviceRef deviceRef, IEnumerable<int> sampleRates)
    {
        using var device = WasapiDevices.Find(deviceRef, DataFlow.Render);
        using var client = device.CreateAudioClient();
        var mix = client.MixFormat;
        return Probe(sampleRates, mix.SampleRate, (rate, depth) =>
        {
            if (deviceRef.Api == AudioApi.WasapiExclusive)
                return ExclusiveCaptureFormats.Candidates(rate, mix, depth)
                    .Any(format => client.IsFormatSupported(AudioClientShareMode.Exclusive, format));
            using var sharedClient = device.CreateAudioClient();
            try
            {
                sharedClient.Initialize(AudioClientShareMode.Shared,
                    AudioClientStreamFlags.AutoConvertPcm | AudioClientStreamFlags.SrcDefaultQuality | AudioClientStreamFlags.EventCallback,
                    1000000, 0, AudioSampleFormats.Create(rate, mix.Channels, depth), Guid.Empty);
                return true;
            }
            catch (AudioFormatNotSupportedException)
            {
                return false;
            }
        });
    }

    static AudioOutputCapabilities QueryAsio(AudioDeviceRef deviceRef, IEnumerable<int> sampleRates)
    {
        using var device = AsioDevice.Open(deviceRef.Id);
        return QueryAsio(device, sampleRates);
    }

    internal static AudioOutputCapabilities QueryAsio(AsioDevice device, IEnumerable<int> sampleRates)
    {
        var outputs = device.Capabilities.OutputChannelInfos.Take(32).ToArray();
        var supportedRates = sampleRates.Append(device.CurrentSampleRate).Distinct().Where(device.IsSampleRateSupported).ToHashSet();
        return Probe(supportedRates, device.CurrentSampleRate, (rate, depth) => supportedRates.Contains(rate) &&
            outputs.Length > 0 && outputs.All(channel => AudioSampleFormats.Matches(channel.type, depth)));
    }
}
