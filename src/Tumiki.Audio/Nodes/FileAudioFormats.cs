// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using NAudio.MediaFoundation;
using NAudio.SoundFile;
using Tumiki.Core.Devices;
using Tumiki.Audio.Resources;

namespace Tumiki.Audio.Nodes;

/// <summary>設定の完全一致で選び、エンコーダーに暗黙の深度変更を任せない。</summary>
public static class FileAudioFormats
{
    internal static string DescribeBitRate(long bitRate, bool approximate = false, bool automatic = false) => bitRate > 0
        ? string.Format(approximate ? Strings.Format_BitRateApprox : Strings.Format_BitRate, bitRate / 1000.0)
        : automatic ? Strings.Format_BitRateAuto : Strings.Format_BitRateUnknown;
    public static readonly int[] StandardRates = [8000, 11025, 12000, 16000, 22050, 24000, 32000, 44100, 48000, 88200, 96000, 176400, 192000, 352800, 384000];
    public static bool CanSetFlacCompression => FileEncodingCapabilities.CanSetFlacCompression;
    public static bool CanSetVorbisQuality => FileEncodingCapabilities.CanSetVorbisQuality;
    public static bool CanSetOpusBitRate => FileEncodingCapabilities.CanSetOpusBitRate;
    public static IReadOnlyList<Mp3EncodingMode> SupportedMp3Modes => FileEncodingCapabilities.SupportedMp3Modes;
    /// <summary>2ch の合計。libsndfile の Opus は 1ch あたり 6〜256 kbps なので、上限は 512 kbps。</summary>
    internal static readonly int[] OpusBitRates = [24000, 32000, 48000, 64000, 96000, 128000, 160000, 192000, 256000, 320000, 384000, 512000];
    internal static SoundFileBitRateMode SoundMode(Mp3EncodingMode mode) => mode switch
    { Mp3EncodingMode.Cbr => SoundFileBitRateMode.Constant, Mp3EncodingMode.Abr => SoundFileBitRateMode.Average, Mp3EncodingMode.Vbr => SoundFileBitRateMode.Variable, _ => throw new ArgumentOutOfRangeException(nameof(mode)) };
    internal static int[] Mp3BitRates(int rate) => rate >= 32000
        ? [32000,40000,48000,56000,64000,80000,96000,112000,128000,160000,192000,224000,256000,320000]
        : rate >= 16000 ? [8000,16000,24000,32000,40000,48000,56000,64000,80000,96000,112000,128000,144000,160000]
        : [8000,16000,24000,32000,40000,48000,56000,64000];
    public static IReadOnlyList<FileEncodingChoice> Choices => FileEncodingCapabilities.Choices;
    public static bool IsLossy(RecordingFileFormat format) => format is RecordingFileFormat.Mp3 or RecordingFileFormat.Aac or RecordingFileFormat.M4a or RecordingFileFormat.Wma or RecordingFileFormat.OggVorbis or RecordingFileFormat.Opus;
    public static string Label(RecordingFileFormat format) => format switch
    {
        RecordingFileFormat.M4a => "M4A (AAC)", RecordingFileFormat.OggVorbis => "Ogg Vorbis",
        RecordingFileFormat.Opus => "Opus", RecordingFileFormat.Aiff => "AIFF", _ => format.ToString().ToUpperInvariant(),
    };
    public static string Extension(RecordingFileFormat format) => format switch
    { RecordingFileFormat.OggVorbis => ".ogg", _ => "." + format.ToString().ToLowerInvariant() };
    internal static Guid Subtype(RecordingFileFormat format) => format switch
    {
        RecordingFileFormat.Flac => AudioSubtypes.MFAudioFormat_FLAC,
        RecordingFileFormat.Mp3 => AudioSubtypes.MFAudioFormat_MP3,
        RecordingFileFormat.Aac or RecordingFileFormat.M4a => AudioSubtypes.MFAudioFormat_AAC,
        RecordingFileFormat.Wma => AudioSubtypes.MFAudioFormat_WMAudioV8,
        _ => throw new ArgumentOutOfRangeException(nameof(format)),
    };
    internal static SoundFileMajorFormat SoundFormat(RecordingFileFormat format) => format switch
    {
        RecordingFileFormat.Wav => SoundFileMajorFormat.Wav, RecordingFileFormat.Aiff => SoundFileMajorFormat.Aiff,
        RecordingFileFormat.Flac => SoundFileMajorFormat.Flac, RecordingFileFormat.Mp3 => SoundFileMajorFormat.Mp3,
        RecordingFileFormat.OggVorbis => SoundFileMajorFormat.OggVorbis, RecordingFileFormat.Opus => SoundFileMajorFormat.Opus,
        RecordingFileFormat.Caf => SoundFileMajorFormat.Caf, RecordingFileFormat.W64 => SoundFileMajorFormat.W64,
        RecordingFileFormat.Au => SoundFileMajorFormat.Au, _ => throw new ArgumentOutOfRangeException(nameof(format)),
    };
    internal static SoundFileSubtype SoundSubtype(AudioBitDepth depth) => depth switch
    {
        AudioBitDepth.Pcm16 => SoundFileSubtype.Pcm16, AudioBitDepth.Pcm24 => SoundFileSubtype.Pcm24,
        AudioBitDepth.Pcm32 => SoundFileSubtype.Pcm32, AudioBitDepth.Float32 => SoundFileSubtype.Float,
        _ => SoundFileSubtype.Default,
    };

    public static IReadOnlyList<FileEncodingChoice> Query(IEnumerable<int> sampleRates) => FileEncodingCapabilities.Query(sampleRates);

    public static FileEncodingChoice Resolve(RecordingOptions options, int engineRate, IReadOnlyList<FileEncodingChoice>? choices = null) =>
        FileEncodingSelector.Resolve(options, engineRate, choices);

    public static FileEncodingChoice Resolve(RecordingOptions options, RecordingMasterSettings master, IReadOnlyList<FileEncodingChoice>? choices = null) =>
        FileEncodingSelector.Resolve(options, master, choices);

    public static IEnumerable<FileEncodingChoice> Candidates(RecordingOptions options, IReadOnlyList<FileEncodingChoice>? choices = null) =>
        FileEncodingSelector.Candidates(options, choices);
}
