// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using NAudio.MediaFoundation;
using NAudio.SoundFile;
using NAudio.Wave;
using Tumiki.Audio.Devices;
using Tumiki.Audio.Resources;

namespace Tumiki.Audio.Nodes;

internal sealed class AudioFileInput : IDisposable
{
    readonly WaveStream _reader;
    public ISampleProvider Samples { get; }
    public string Description { get; }
    public AudioFileInput(string path)
    {
        // AudioFileReader は、MP3 などを Media Foundation で開き、URL ならその先へ接続しに行く。設定の読み取り (FileNodeSettings.GetPath) でも断っているが、
        // ほかの経路から URL が来ても、ネットワークへ出ないよう、ここでも断る。
        if (Session.ProjectOpenCheck.IsUrl(path)) throw new InvalidDataException(Strings.File_UrlNotAllowed);
        try { var reader = new AudioFileReader(path); _reader = reader; Samples = reader; }
        catch (Exception primary)
        {
            try { var reader = new SoundFileReader(path); _reader = reader; Samples = reader; }
            catch (Exception secondary) { throw new InvalidDataException($"{primary.Message} / SoundFile: {secondary.Message}", primary); }
        }
        try { Description = Describe(path, Samples.WaveFormat); }
        catch (Exception ex) when (ex is IOException or ArgumentException or NotSupportedException)
        {
            // メタデータが取れなくても、デコードできる音声の再生は継続する。
            Description = $"{Path.GetExtension(path).TrimStart('.').ToUpperInvariant()} / {Samples.WaveFormat.SampleRate} Hz / {Strings.Format_BitDepthUnknown}";
        }
    }

    static string Describe(string path, WaveFormat decoded)
    {
        var extension = Path.GetExtension(path).ToLowerInvariant();
        if (extension is ".wav" or ".wave")
        {
            using var reader = new WaveFileReader(path);
            return $"WAV / {reader.WaveFormat.SampleRate} Hz / {DescribeWave(reader.WaveFormat)}";
        }
        if (extension is ".aif" or ".aiff")
        {
            using var reader = new AiffFileReader(path);
            return $"AIFF / {reader.WaveFormat.SampleRate} Hz / {DescribeWave(reader.WaveFormat)}";
        }
        try
        {
            using var reader = new SoundFileReader(path);
            var subtype = reader.SourceFormat & 0xffff;
            var container = (reader.SourceFormat & 0xfff0000) switch
            { 0x170000 => "FLAC", 0x200000 => subtype == 0x64 ? "Opus" : "Ogg Vorbis", 0x180000 => "CAF", 0xb0000 => "W64", 0x30000 => "AU", 0x230000 => "MP3", _ => extension.TrimStart('.').ToUpperInvariant() };
            var bits = subtype switch { 1 or 5 => "8bit PCM", 2 => "16bit PCM", 3 => "24bit PCM", 4 => "32bit PCM", 6 => "32bit float", 7 => "64bit float", _ => DescribeSoundFileBitRate(reader, path) };
            return $"{container} / {reader.WaveFormat.SampleRate} Hz / {bits}";
        }
        catch (Exception ex) when (ex is DllNotFoundException or BadImageFormatException or EntryPointNotFoundException or SoundFileException)
        {
            var container = extension switch { ".m4a" => "M4A", ".aac" => "AAC", _ => extension.TrimStart('.').ToUpperInvariant() };
            try
            {
                var native = MediaFoundationReader.GetSourceAudioFormat(path);
                var codec = native.SubType == AudioSubtypes.MFAudioFormat_AAC ? "AAC" : native.SubType == AudioSubtypes.MFAudioFormat_ALAC ? "ALAC" : "";
                if (extension == ".m4a" && codec.Length > 0) container += $" ({codec})";
                var lossless = native.SubType == AudioSubtypes.MFAudioFormat_ALAC || native.SubType == AudioSubtypes.MFAudioFormat_FLAC || native.SubType == AudioSubtypes.MFAudioFormat_WMAudio_Lossless;
                var bits = lossless ? native.BitsPerSample > 0 ? $"{native.BitsPerSample}bit" : Strings.Format_BitDepthUnknown : FileAudioFormats.DescribeBitRate(native.BitRate);
                return $"{container} / {native.SampleRate} Hz / {bits}";
            }
            catch (Exception metadataError) when (metadataError is System.Runtime.InteropServices.COMException or NotSupportedException)
            {
                return $"{container} / {decoded.SampleRate} Hz / {Strings.Format_BitRateUnknown}";
            }
        }
    }
    static string DescribeSoundFileBitRate(SoundFileReader reader, string path)
    {
        var bitRate = reader.CurrentBitRate;
        if (bitRate <= 0)
        {
            // メタデータを読む専用リーダーなので、先頭を読んでも再生位置には影響しない。
            reader.Read(new float[1024 * reader.WaveFormat.Channels]);
            bitRate = reader.CurrentBitRate;
        }
        if (bitRate <= 0 && reader.TotalTime.TotalSeconds > 0)
            bitRate = (long)(new FileInfo(path).Length * 8.0 / reader.TotalTime.TotalSeconds);
        return FileAudioFormats.DescribeBitRate(bitRate, approximate: true);
    }
    static string DescribeWave(WaveFormat format) => SampleConverter.GetKind(format) == SampleConverter.SampleKind.Unsupported
        ? $"{format.Encoding} / {FileAudioFormats.DescribeBitRate((long)format.AverageBytesPerSecond * 8)}" : SampleConverter.DescribeFormat(format);
    public void Dispose() => _reader.Dispose();
}
