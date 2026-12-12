// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using NAudio.Wave;
using Tumiki.Audio.Devices;
using Tumiki.Core.Devices;

namespace Tumiki.Audio.Nodes;

public sealed record FileEncodingChoice(RecordingFileFormat Format, int SampleRate, AudioBitDepth BitDepth,
    int BitRate, FileEncoderBackend Backend, Mp3EncodingMode Mp3Mode = Mp3EncodingMode.Default)
{
    public int? FlacCompressionLevel { get; init; }
    public int? VorbisQuality { get; init; }
    public int Mp3VbrQuality { get; init; } = 2;
    public bool IsLossy => FileAudioFormats.IsLossy(Format);

    /// <summary>
    /// 書き出しで量子化し、ディザが効くか (RecordingFileWriter.Write の分かれ方に合わせる)。
    /// 圧縮形式は、Media Foundation には 16bit PCM にしてから渡すので効き、SoundFile には float のまま渡すので効かない。
    /// </summary>
    public bool AppliesDither => IsLossy
        ? Backend == FileEncoderBackend.MediaFoundation
        : BitDepth is AudioBitDepth.Pcm16 or AudioBitDepth.Pcm24;
    public WaveFormat PcmFormat => AudioSampleFormats.Create(SampleRate, 2, IsLossy ? AudioBitDepth.Pcm16 : BitDepth);
    public string Description => Describe();
    public string Describe(long? currentBitRate = null) => $"{FileAudioFormats.Label(Format)} / {SampleRate} Hz / {(IsLossy ? FileAudioFormats.DescribeBitRate(currentBitRate ?? BitRate, currentBitRate.HasValue, BitRate == 0 && !currentBitRate.HasValue) : SampleConverter.DescribeFormat(PcmFormat))}";
}
