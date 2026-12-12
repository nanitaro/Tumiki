// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using NAudio.Wave;

namespace Tumiki.Audio.Devices;

public sealed record DeviceAudioFormat(int SampleRate, string SampleFormat)
{
    internal static DeviceAudioFormat FromWaveFormat(WaveFormat format) =>
        new(format.SampleRate, SampleConverter.DescribeFormat(format));
}
