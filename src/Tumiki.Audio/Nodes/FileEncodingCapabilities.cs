// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using NAudio.MediaFoundation;
using NAudio.SoundFile;
using NAudio.Wave;
using Tumiki.Core.Devices;
using static Tumiki.Audio.Nodes.FileAudioFormats;

namespace Tumiki.Audio.Nodes;

/// <summary>利用可能なエンコーダーの能力を調べ、必要になるまで調査を遅らせる。</summary>
internal static class FileEncodingCapabilities
{
    static readonly Lazy<IReadOnlyList<FileEncodingChoice>> Cached = new(() => Query(StandardRates));
    static readonly Lazy<bool> FlacOptions = new(() => ProbeSoundOptions(RecordingFileFormat.Flac, new() { CompressionLevel = 0.5 }));
    static readonly Lazy<bool> VorbisOptions = new(() => ProbeSoundOptions(RecordingFileFormat.OggVorbis, new() { VbrQuality = 0.5 }));
    static readonly Lazy<IReadOnlyList<Mp3EncodingMode>> Mp3Modes = new(() => Enum.GetValues<Mp3EncodingMode>()
        .Where(m => m != Mp3EncodingMode.Default && ProbeSoundOptions(RecordingFileFormat.Mp3,
            new() { CompressionLevel = 0.2, BitRateMode = SoundMode(m) })).ToArray());
    public static bool CanSetFlacCompression => FlacOptions.Value;
    static readonly Lazy<bool> OpusOptions = new(() => ProbeSoundOptions(RecordingFileFormat.Opus, new() { CompressionLevel = 0.5 }));
    public static bool CanSetVorbisQuality => VorbisOptions.Value;
    public static bool CanSetOpusBitRate => OpusOptions.Value;
    public static IReadOnlyList<Mp3EncodingMode> SupportedMp3Modes => Mp3Modes.Value;
    static bool ProbeSoundOptions(RecordingFileFormat format, SoundFileWriterOptions options)
    {
        try
        {
            using var memory = new MemoryStream();
            using var writer = new SoundFileWriter(memory, WaveFormat.CreateIeeeFloatWaveFormat(48000, 2), SoundFormat(format), options);
            writer.WriteSamples(new float[256]);
            return options.BitRateMode is null || writer.BitRateMode == options.BitRateMode;
        }
        catch (Exception ex) when (ex is DllNotFoundException or BadImageFormatException or EntryPointNotFoundException or SoundFileException or ArgumentException) { return false; }
    }

    public static IReadOnlyList<FileEncodingChoice> Choices => Cached.Value;

    public static IReadOnlyList<FileEncodingChoice> Query(IEnumerable<int> sampleRates)
    {
        var rates = sampleRates.Where(r => r > 0).Distinct().ToArray();
        var choices = new List<FileEncodingChoice>();
        AudioBitDepth[] depths = [AudioBitDepth.Float32, AudioBitDepth.Pcm32, AudioBitDepth.Pcm24, AudioBitDepth.Pcm16];
        foreach (var format in new[] { RecordingFileFormat.Wav, RecordingFileFormat.Aiff })
            foreach (var rate in rates)
                foreach (var depth in depths.Where(d => format != RecordingFileFormat.Aiff || d != AudioBitDepth.Float32))
                    choices.Add(new(format, rate, depth, 0, format == RecordingFileFormat.Wav ? FileEncoderBackend.Wave : FileEncoderBackend.Aiff));
        foreach (var format in new[] { RecordingFileFormat.Flac, RecordingFileFormat.Mp3, RecordingFileFormat.Aac, RecordingFileFormat.M4a, RecordingFileFormat.Wma })
        {
            try
            {
                var types = MediaFoundationEncoder.GetOutputMediaTypes(Subtype(format));
                try
                {
                    foreach (var type in types)
                    {
                        if (type.ChannelCount != 2) continue;
                        var depth = format == RecordingFileFormat.Flac
                            ? type.TryGetUInt32(MediaFoundationAttributes.MF_MT_AUDIO_BITS_PER_SAMPLE) switch
                            { 16 => AudioBitDepth.Pcm16, 24 => AudioBitDepth.Pcm24, 32 => AudioBitDepth.Pcm32, _ => (AudioBitDepth?)null }
                            : AudioBitDepth.Auto;
                        if (depth is null) continue;
                        var bitrate = format == RecordingFileFormat.Flac ? 0 : type.AverageBytesPerSecond * 8;
                        choices.Add(new(format, type.SampleRate, depth.Value, bitrate, FileEncoderBackend.MediaFoundation));
                    }
                }
                finally { foreach (var type in types) type.Dispose(); }
            }
            catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or MediaFoundationException or NotSupportedException) { }
        }
        try
        {
            _ = SoundFileCapabilities.LibraryVersion;
            foreach (var format in new[] { RecordingFileFormat.Flac, RecordingFileFormat.Mp3, RecordingFileFormat.OggVorbis, RecordingFileFormat.Opus, RecordingFileFormat.Caf, RecordingFileFormat.W64, RecordingFileFormat.Au })
                foreach (var rate in rates)
                    foreach (var depth in IsLossy(format) ? new[] { AudioBitDepth.Auto } : depths)
                        if (SoundFileCapabilities.IsFormatSupported(SoundFormat(format), SoundSubtype(depth), rate, 2))
                        {
                            choices.Add(new(format, rate, depth, 0, FileEncoderBackend.SoundFile));
                            if (format == RecordingFileFormat.Mp3)
                                foreach (var mode in SupportedMp3Modes)
                                    foreach (var bitrate in mode == Mp3EncodingMode.Vbr ? new[] { 0 } : Mp3BitRates(rate))
                                        choices.Add(new(format, rate, depth, bitrate, FileEncoderBackend.SoundFile, mode));
                            if (format == RecordingFileFormat.Opus && CanSetOpusBitRate)
                                foreach (var bitrate in OpusBitRates)
                                    choices.Add(new(format, rate, depth, bitrate, FileEncoderBackend.SoundFile));
                        }
        }
        catch (Exception ex) when (ex is DllNotFoundException or BadImageFormatException or EntryPointNotFoundException) { }
        return choices.Distinct().ToArray();
    }
}
