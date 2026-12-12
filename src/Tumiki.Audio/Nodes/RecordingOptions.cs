// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Text.Json.Nodes;
using Tumiki.Core.Devices;

namespace Tumiki.Audio.Nodes;

public enum RecordingFileFormat { Wav, Aiff, Flac, Mp3, Aac, M4a, Wma, OggVorbis, Opus, Caf, W64, Au }
public enum FileEncoderBackend { Wave, Aiff, MediaFoundation, SoundFile }
public enum Mp3EncodingMode { Default, Cbr, Abr, Vbr }
public sealed record RecordingMasterSettings(int SampleRate, AudioBitDepth BitDepth, AudioDitherMode Dither,
    bool MuteDitherOnSilence = false);
public interface IMasterAudioAwareNode
{
    void SetMasterAudio(RecordingMasterSettings master);
}

public sealed record RecordingOptions(RecordingFileFormat Format = RecordingFileFormat.Wav,
    int SampleRate = 0, AudioBitDepth BitDepth = AudioBitDepth.Float32,
    int BitRate = 192000, AudioDitherMode Dither = AudioDitherMode.Auto,
    bool FollowMasterBitDepth = false, bool FollowMasterDither = false,
    int? FlacCompressionLevel = null, int? VorbisQuality = null,
    Mp3EncodingMode Mp3Mode = Mp3EncodingMode.Default, int Mp3VbrQuality = 2, bool MuteDitherOnSilence = false)
{
    public static RecordingOptions FromJson(JsonObject settings) => new(
        Parse(settings, "fileFormat", RecordingFileFormat.Wav),
        settings["sampleRate"]?.GetValue<int>() ?? 0,
        Parse(settings, "bitDepth", AudioBitDepth.Float32),
        settings["bitRate"]?.GetValue<int>() ??
            (Parse(settings, "fileFormat", RecordingFileFormat.Wav) == RecordingFileFormat.Mp3 &&
             Parse(settings, "mp3Mode", Mp3EncodingMode.Default) == Mp3EncodingMode.Default ? 0 : 192000),
        Parse(settings, "dither", AudioDitherMode.Auto),
        settings["followMasterBitDepth"]?.GetValue<bool>() ?? false,
        settings["followMasterDither"]?.GetValue<bool>() ?? false,
        settings["flacCompressionLevel"]?.GetValue<int>(), settings["vorbisQuality"]?.GetValue<int>(),
        Parse(settings, "mp3Mode", Mp3EncodingMode.Default), settings["mp3VbrQuality"]?.GetValue<int>() ?? 2,
        settings["muteDitherOnSilence"]?.GetValue<bool>() ?? false);

    public AudioDitherMode ResolveDither(RecordingMasterSettings master) => FollowMasterDither ? master.Dither : Dither;

    /// <summary>「マスターに合わせる」では、ディザの方式と一緒に、無音で止める設定も合わせる。</summary>
    public bool ResolveMuteDitherOnSilence(RecordingMasterSettings master) => FollowMasterDither ? master.MuteDitherOnSilence : MuteDitherOnSilence;

    static T Parse<T>(JsonObject settings, string key, T fallback) where T : struct, Enum =>
        settings[key] is null ? fallback : Enum.TryParse<T>(settings[key]!.GetValue<string>(), out var value) && Enum.IsDefined(value)
            ? value : throw new ArgumentException($"不明な録音設定です: {key}");
}
