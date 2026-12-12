// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Runtime.InteropServices;
using NAudio.MediaFoundation;
using NAudio.SoundFile;
using NAudio.Wave;
using Tumiki.Audio.Devices;
using Tumiki.Core.Devices;

namespace Tumiki.Audio.Nodes;

internal static class RecordingFileWriter
{
    /// <summary>テイク全体を一つの書き込みスレッドで処理し、Fs 変換後に一度だけ量子化する。</summary>
    public static void Write(string path, FileEncodingChoice choice, AudioDitherMode dither, IWaveProvider source, Action<long>? reportBitRate = null,
        bool muteDitherOnSilence = false)
    {
        using var resampler = source.WaveFormat.SampleRate == choice.SampleRate ? null
            : new MediaFoundationResampler(source, WaveFormat.CreateIeeeFloatWaveFormat(choice.SampleRate, 2)) { ResamplerQuality = 60 };
        var samples = (IWaveProvider?)resampler ?? source;
        if (choice.Backend == FileEncoderBackend.SoundFile)
        {
            using var writer = new SoundFileWriter(path, samples.WaveFormat, FileAudioFormats.SoundFormat(choice.Format),
                SoundOptions(choice));
            var input = new byte[4096 * 2 * sizeof(float)];
            var integer = !choice.IsLossy && choice.BitDepth != AudioBitDepth.Float32;
            var bits = choice.PcmFormat.BitsPerSample;
            var converter = integer ? new PcmOutputConverter(new WaveFormatExtensible(choice.SampleRate, 32, 2, false, bits, 3), dither,
                muteOnSilence: muteDitherOnSilence) : null;
            var pcm = new byte[input.Length];
            int read;
            while ((read = samples.Read(input)) > 0)
            {
                if (converter is null) writer.Write(input.AsSpan(0, read));
                else
                {
                    converter.ConvertInterleaved(MemoryMarshal.Cast<byte, float>(input.AsSpan(0, read)), pcm);
                    writer.WritePcm32(MemoryMarshal.Cast<byte, int>(pcm.AsSpan(0, read)));
                }
                if (choice.IsLossy && writer.CurrentBitRate is > 0 and var bitRate) reportBitRate?.Invoke(bitRate);
            }
            return;
        }

        var quantized = new QuantizedProvider(samples, choice.PcmFormat, dither, muteDitherOnSilence);
        if (choice.Backend == FileEncoderBackend.MediaFoundation)
        {
            // 簡易 API の「最も近い値」への変更を使わず、候補と一致するメディア型を選ぶ。
            var types = MediaFoundationEncoder.GetOutputMediaTypes(FileAudioFormats.Subtype(choice.Format));
            try
            {
                var selected = types.FirstOrDefault(t => t.ChannelCount == 2 && t.SampleRate == choice.SampleRate &&
                    (choice.IsLossy ? t.AverageBytesPerSecond * 8 == choice.BitRate : t.TryGetUInt32(MediaFoundationAttributes.MF_MT_AUDIO_BITS_PER_SAMPLE) == choice.PcmFormat.BitsPerSample))
                    ?? throw new NotSupportedException("録音エンコーダーの対応形式が変わりました");
                using var encoder = new MediaFoundationEncoder(selected) { DefaultReadBufferSize = 4096 * choice.PcmFormat.BlockAlign };
                encoder.Encode(path, quantized);
            }
            finally { foreach (var type in types) type.Dispose(); }
            return;
        }
        using Stream destination = choice.Backend == FileEncoderBackend.Wave
            ? new WaveFileWriter(path, choice.PcmFormat, new WaveFileWriterOptions { EnableRf64 = true })
            : new AiffFileWriter(path, choice.PcmFormat);
        var buffer = new byte[4096 * choice.PcmFormat.BlockAlign];
        int count;
        while ((count = quantized.Read(buffer)) > 0) destination.Write(buffer.AsSpan(0, count));
    }

    internal static SoundFileWriterOptions SoundOptions(FileEncodingChoice choice)
    {
        var options = new SoundFileWriterOptions { Subtype = FileAudioFormats.SoundSubtype(choice.BitDepth),
            CompressionLevel = choice.FlacCompressionLevel / 8.0, VbrQuality = choice.VorbisQuality / 10.0 };
        if (choice.Format == RecordingFileFormat.Mp3 && choice.Mp3Mode != Mp3EncodingMode.Default)
        {
            options.BitRateMode = FileAudioFormats.SoundMode(choice.Mp3Mode);
            var rates = FileAudioFormats.Mp3BitRates(choice.SampleRate);
            options.CompressionLevel = choice.Mp3Mode == Mp3EncodingMode.Vbr ? choice.Mp3VbrQuality / 10.0
                : Math.Clamp((rates[^1] / 1000.0 - choice.BitRate / 1000.0 - 0.001) / ((rates[^1] - rates[0]) / 1000.0), 0, 1);
        }
        if (choice.Format == RecordingFileFormat.Opus && choice.BitRate > 0)
        {
            // libsndfile の Opus は、圧縮値 c を 1ch あたり (int)((1 - c) * 250000 + 6000) bps にする。
            // 切り捨てで 1 bps 下がらないよう、半分だけ上を狙う。
            var perChannel = choice.BitRate / 2.0;
            options.CompressionLevel = Math.Clamp(1 - (perChannel + 0.5 - 6000) / 250000.0, 0, 1);
        }
        return options;
    }

    sealed class QuantizedProvider(IWaveProvider source, WaveFormat format, AudioDitherMode dither, bool muteDitherOnSilence) : IWaveProvider
    {
        readonly PcmOutputConverter _converter = new(format, dither, muteOnSilence: muteDitherOnSilence);
        byte[] _input = [];
        public WaveFormat WaveFormat => format;
        public int Read(Span<byte> buffer)
        {
            int frames = buffer.Length / format.BlockAlign;
            if (_input.Length < frames * 8) _input = new byte[frames * 8];
            int read = source.Read(_input.AsSpan(0, frames * 8));
            _converter.ConvertInterleaved(MemoryMarshal.Cast<byte, float>(_input.AsSpan(0, read)), buffer);
            return read / 8 * format.BlockAlign;
        }
    }
}
