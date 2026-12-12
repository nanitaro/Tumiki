// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using Tumiki.Core.Devices;
using static Tumiki.Audio.Nodes.FileAudioFormats;

namespace Tumiki.Audio.Nodes;

/// <summary>能力一覧から録音設定に合う形式を選ぶ。候補の順序と深度の優先順位を保つ。</summary>
internal static class FileEncodingSelector
{
    public static FileEncodingChoice Resolve(RecordingOptions options, int engineRate, IReadOnlyList<FileEncodingChoice>? choices = null)
        => Resolve(options, new RecordingMasterSettings(engineRate, AudioBitDepth.Float32, AudioDitherMode.Auto), choices);

    public static FileEncodingChoice Resolve(RecordingOptions options, RecordingMasterSettings master, IReadOnlyList<FileEncodingChoice>? choices = null)
    {
        choices ??= Choices;
        if (options.FlacCompressionLevel is < 0 or > 8 || options.VorbisQuality is < 0 or > 10 || options.Mp3VbrQuality is < 0 or > 9)
            throw new NotSupportedException("エンコード品質の指定が範囲外です");
        var candidates = Candidates(options, choices).ToArray();
        var rate = options.SampleRate == 0
            ? candidates.Select(c => c.SampleRate).OrderBy(r => Math.Abs((long)r - master.SampleRate)).FirstOrDefault()
            : options.SampleRate;
        var atRate = candidates.Where(c => c.SampleRate == rate).ToArray();
        var depth = IsLossy(options.Format) ? AudioBitDepth.Auto : options.FollowMasterBitDepth
            ? atRate.Select(c => c.BitDepth).Distinct().OrderBy(d => DepthDistance(master.BitDepth, d)).FirstOrDefault()
            : options.BitDepth;
        var selected = atRate.Where(c => c.BitDepth == depth).OrderBy(c => c.Backend).FirstOrDefault()
            ?? throw new NotSupportedException("指定した録音形式・Fs・ビット深度・ビットレートの組み合わせに対応していません");
        return selected with { FlacCompressionLevel = options.Format == RecordingFileFormat.Flac ? options.FlacCompressionLevel : null,
            VorbisQuality = options.Format == RecordingFileFormat.OggVorbis ? options.VorbisQuality : null, Mp3VbrQuality = options.Mp3VbrQuality };
    }

    public static IEnumerable<FileEncodingChoice> Candidates(RecordingOptions options, IReadOnlyList<FileEncodingChoice>? choices = null)
    {
        return (choices ?? Choices).Where(c => c.Format == options.Format &&
            (IsLossy(options.Format) || options.FollowMasterBitDepth || c.BitDepth == options.BitDepth) &&
            (options.Format != RecordingFileFormat.Mp3 || c.Mp3Mode == options.Mp3Mode) &&
            (!c.IsLossy || c.BitRate == (options.Mp3Mode == Mp3EncodingMode.Vbr && options.Format == RecordingFileFormat.Mp3 ? 0 : options.BitRate)) &&
            (options.Format != RecordingFileFormat.Flac || options.FlacCompressionLevel is null || (CanSetFlacCompression && c.Backend == FileEncoderBackend.SoundFile)) &&
            (options.Format != RecordingFileFormat.OggVorbis || options.VorbisQuality is null || CanSetVorbisQuality));
    }
    static int DepthDistance(AudioBitDepth source, AudioBitDepth target)
    {
        if (source == target) return 0;
        int Bits(AudioBitDepth d) => d is AudioBitDepth.Pcm16 ? 16 : d is AudioBitDepth.Pcm24 ? 24 : 32;
        var difference = Bits(target) - Bits(source);
        // float 非対応なら同じ幅の整数を優先し、整数は精度を落とさない形式を先に選ぶ。
        return difference >= 0 ? difference + 1 : 100 - difference;
    }
}
