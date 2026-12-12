// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using NAudio.CoreAudioApi;
using NAudio.Wave;
using Tumiki.Core.Devices;

namespace Tumiki.Audio.Devices;

internal static class ExclusiveCaptureFormats
{
    public static IEnumerable<WaveFormat> Candidates(int sampleRate, WaveFormat mixFormat, AudioBitDepth bitDepth = AudioBitDepth.Auto) =>
        EnumerateCandidates(sampleRate, mixFormat).Where(format => AudioSampleFormats.Matches(format, bitDepth));

    static IEnumerable<WaveFormat> EnumerateCandidates(int sampleRate, WaveFormat mixFormat)
    {
        var channels = mixFormat.Channels;
        var channelMasks = new HashSet<int> { 0, channels == 1 ? 4 : channels >= 32 ? -1 : (1 << channels) - 1 };
        if (mixFormat is WaveFormatExtensible extensible) channelMasks.Add(extensible.ChannelMask);

        yield return WaveFormat.CreateIeeeFloatWaveFormat(sampleRate, channels);
        foreach (var channelMask in channelMasks)
            yield return new WaveFormatExtensible(sampleRate, 32, channels, true, 32, channelMask);

        if (mixFormat.SampleRate == sampleRate && SampleConverter.GetKind(mixFormat) != SampleConverter.SampleKind.Unsupported)
            yield return mixFormat;

        foreach (var bits in new[] { 32, 24, 16 })
        {
            yield return new WaveFormat(sampleRate, bits, channels);
            foreach (var channelMask in channelMasks)
            {
                yield return new WaveFormatExtensible(sampleRate, bits, channels, false, bits, channelMask);
                if (bits == 32)
                    yield return new WaveFormatExtensible(sampleRate, 32, channels, false, 24, channelMask);
            }
        }
    }

    public static T Start<T>(IEnumerable<WaveFormat> formats, Func<WaveFormat, T> create, Action<T> start) where T : class, IDisposable
    {
        Exception? last = null;
        foreach (var format in formats)
        {
            T? recorder = null;
            try
            {
                recorder = create(format);
                start(recorder);
                return recorder;
            }
            catch (AudioFormatNotSupportedException ex)
            {
                last = ex;
                recorder?.Dispose();
            }
            catch
            {
                recorder?.Dispose();
                throw;
            }
        }
        throw new NotSupportedException("WASAPI 排他入力で開始できるサンプル形式がありません。", last);
    }
}
