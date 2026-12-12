// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using NAudio.Wave;
using NAudio.Wave.Asio;
using Tumiki.Core.Devices;

namespace Tumiki.Audio.Devices;

internal static class AudioSampleFormats
{
    public static AudioBitDepth BitDepthOf(WaveFormat format)
    {
        if (SampleConverter.GetKind(format) == SampleConverter.SampleKind.Float32) return AudioBitDepth.Float32;
        int bits = format is WaveFormatExtensible ext && ext.ValidBitsPerSample > 0 ? ext.ValidBitsPerSample : format.BitsPerSample;
        return bits <= 16 ? AudioBitDepth.Pcm16 : bits <= 24 ? AudioBitDepth.Pcm24 : AudioBitDepth.Pcm32;
    }
    public static WaveFormat FromAsio(int sampleRate, int channels, AsioSampleType format) => Create(sampleRate, channels, format switch
    {
        AsioSampleType.Int16LSB => AudioBitDepth.Pcm16,
        AsioSampleType.Int24LSB => AudioBitDepth.Pcm24,
        AsioSampleType.Int32LSB => AudioBitDepth.Pcm32,
        AsioSampleType.Float32LSB => AudioBitDepth.Float32,
        _ => throw new NotSupportedException($"対応していないASIO形式です: {format}"),
    });

    public static WaveFormat Create(int sampleRate, int channels, AudioBitDepth bitDepth) => bitDepth switch
    {
        AudioBitDepth.Auto or AudioBitDepth.Float32 => WaveFormat.CreateIeeeFloatWaveFormat(sampleRate, channels),
        AudioBitDepth.Pcm32 => new WaveFormat(sampleRate, 32, channels),
        AudioBitDepth.Pcm24 => new WaveFormat(sampleRate, 24, channels),
        AudioBitDepth.Pcm16 => new WaveFormat(sampleRate, 16, channels),
        _ => throw new NotSupportedException($"対応していないビット深度です: {bitDepth}"),
    };

    public static bool Matches(WaveFormat format, AudioBitDepth bitDepth)
    {
        if (bitDepth == AudioBitDepth.Auto) return true;
        var expected = Create(format.SampleRate, format.Channels, bitDepth);
        var validBits = format is WaveFormatExtensible extensible && extensible.ValidBitsPerSample > 0
            ? extensible.ValidBitsPerSample : format.BitsPerSample;
        return SampleConverter.GetKind(format) == SampleConverter.GetKind(expected) && validBits == expected.BitsPerSample
            || bitDepth == AudioBitDepth.Pcm24 && SampleConverter.GetKind(format) == SampleConverter.SampleKind.Pcm32 && validBits == 24;
    }

    public static bool Matches(AsioSampleType format, AudioBitDepth bitDepth) => bitDepth == AudioBitDepth.Auto || (format, bitDepth) switch
    {
        (AsioSampleType.Float32LSB, AudioBitDepth.Float32) => true,
        (AsioSampleType.Int32LSB, AudioBitDepth.Pcm32) => true,
        (AsioSampleType.Int24LSB, AudioBitDepth.Pcm24) => true,
        (AsioSampleType.Int16LSB, AudioBitDepth.Pcm16) => true,
        _ => false,
    };

    public static IEnumerable<WaveFormat> ExclusiveOutputCandidates(int sampleRate, WaveFormat mixFormat, AudioBitDepth bitDepth, bool allowRateChange)
    {
        var rates = allowRateChange ? new[] { sampleRate, mixFormat.SampleRate, 44100, 48000 }.Distinct() : [sampleRate];
        foreach (var rate in rates)
            foreach (var format in ExclusiveCaptureFormats.Candidates(rate, mixFormat, bitDepth))
                yield return format;
    }
}
