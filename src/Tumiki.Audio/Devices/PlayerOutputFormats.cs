// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using NAudio.Wave;
using Tumiki.Core.Devices;

namespace Tumiki.Audio.Devices;

/// <summary>出力形式の候補と採用条件。デバイスの生成や初期化は、呼び出し側が行う。</summary>
internal static class PlayerOutputFormats
{
    public static IEnumerable<WaveFormat> Candidates(DeviceOpenContext context, int channels, bool exclusive, WaveFormat? mixFormat, bool isMaster)
    {
        // 自動は float、16bit PCM の順。明示した深度では、別の深度へ切り替えない。
        if (context.BitDepth == AudioBitDepth.Auto)
            return [WaveFormat.CreateIeeeFloatWaveFormat(context.SampleRate, channels), new WaveFormat(context.SampleRate, 16, channels)];
        return exclusive
            ? AudioSampleFormats.ExclusiveOutputCandidates(context.SampleRate, mixFormat!, context.BitDepth, isMaster)
            : [AudioSampleFormats.Create(context.SampleRate, channels, context.BitDepth)];
    }

    public static WaveFormat ResolveExclusive(WaveFormat requested, DeviceOpenContext context, WaveFormat mixFormat, bool isMaster,
        Func<WaveFormat, bool> isSupported, Func<WaveFormat, WaveFormat?> getSupported)
    {
        if (isSupported(requested)) return requested;
        if (context.BitDepth != AudioBitDepth.Auto)
            throw new NotSupportedException($"対応していない出力形式です: {requested.SampleRate} Hz / {SampleConverter.DescribeFormat(requested)}");
        return getSupported(requested)
            ?? AudioSampleFormats.ExclusiveOutputCandidates(context.SampleRate, mixFormat, AudioBitDepth.Auto, isMaster)
                .FirstOrDefault(isSupported)
            ?? throw new NotSupportedException("対応する排他出力形式がありません");
    }

    public static void ValidateSampleRate(WaveFormat actual, DeviceOpenContext context, bool isMaster)
    {
        if (!isMaster && actual.SampleRate != context.SampleRate)
            throw new NotSupportedException($"追加出力のサンプルレート ({actual.SampleRate} Hz) がエンジン ({context.SampleRate} Hz) と違います");
    }
}
