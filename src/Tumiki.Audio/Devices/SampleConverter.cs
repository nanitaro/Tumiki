// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Buffers.Binary;
using NAudio.Wave;
using NAudio.Wave.Asio;
using Tumiki.Audio.Resources;

namespace Tumiki.Audio.Devices;

/// <summary>デバイスのサンプル形式と、32bit float (チャンネル交互) の相互変換。</summary>
public static class SampleConverter
{
    static readonly Guid s_subtypePcm = new("00000001-0000-0010-8000-00aa00389b71");
    static readonly Guid s_subtypeFloat = new("00000003-0000-0010-8000-00aa00389b71");

    public enum SampleKind { Float32, Pcm16, Pcm24, Pcm32, Unsupported }

    public static string DescribeFormat(AsioSampleType format) => format switch
    {
        AsioSampleType.Int16LSB => "16bit PCM",
        AsioSampleType.Int24LSB => "24bit PCM",
        AsioSampleType.Int32LSB => "32bit PCM",
        AsioSampleType.Float32LSB => "32bit float",
        _ => format.ToString(),
    };

    public static string DescribeFormat(WaveFormat format)
    {
        var kind = GetKind(format);
        var encoding = kind == SampleKind.Float32 ? "float"
            : kind != SampleKind.Unsupported ? "PCM" : format.Encoding.ToString();
        if (format is WaveFormatExtensible extensible && extensible.ValidBitsPerSample > 0 && extensible.ValidBitsPerSample != format.BitsPerSample)
            return string.Format(Strings.Format_PaddedBits, extensible.ValidBitsPerSample, encoding, format.BitsPerSample);
        return $"{format.BitsPerSample}bit {encoding}";
    }

    public static SampleKind GetKind(WaveFormat format)
    {
        var isFloat = format.Encoding == WaveFormatEncoding.IeeeFloat;
        var isPcm = format.Encoding == WaveFormatEncoding.Pcm;
        if (format is WaveFormatExtensible ext)
        {
            isFloat = ext.SubFormat == s_subtypeFloat;
            isPcm = ext.SubFormat == s_subtypePcm;
        }
        return (isFloat, isPcm, format.BitsPerSample) switch
        {
            (true, _, 32) => SampleKind.Float32,
            (_, true, 16) => SampleKind.Pcm16,
            (_, true, 24) => SampleKind.Pcm24,
            (_, true, 32) => SampleKind.Pcm32,
            _ => SampleKind.Unsupported,
        };
    }

    public static int BytesPerSample(SampleKind kind) => kind switch
    {
        SampleKind.Pcm16 => 2,
        SampleKind.Pcm24 => 3,
        _ => 4,
    };

    /// <summary>デバイスのバイト列を float に変換する。変換したサンプル数を返す。</summary>
    public static int ToFloat(ReadOnlySpan<byte> source, SampleKind kind, Span<float> destination)
    {
        var bps = BytesPerSample(kind);
        var count = Math.Min(source.Length / bps, destination.Length);
        switch (kind)
        {
            case SampleKind.Float32:
                for (int i = 0; i < count; i++) destination[i] = BinaryPrimitives.ReadSingleLittleEndian(source.Slice(i * 4));
                break;
            case SampleKind.Pcm16:
                for (int i = 0; i < count; i++) destination[i] = BinaryPrimitives.ReadInt16LittleEndian(source.Slice(i * 2)) / 32768f;
                break;
            case SampleKind.Pcm24:
                for (int i = 0; i < count; i++)
                {
                    var b = source.Slice(i * 3);
                    var v = (b[0] << 8 | b[1] << 16 | b[2] << 24) >> 8;
                    destination[i] = v / 8388608f;
                }
                break;
            case SampleKind.Pcm32:
                for (int i = 0; i < count; i++) destination[i] = BinaryPrimitives.ReadInt32LittleEndian(source.Slice(i * 4)) / 2147483648f;
                break;
            default:
                destination.Slice(0, count).Clear();
                break;
        }
        return count;
    }

    /// <summary>float をデバイスのバイト列に変換する (範囲外は丸める)。変換したサンプル数を返す。</summary>
    public static int FromFloat(ReadOnlySpan<float> source, SampleKind kind, Span<byte> destination)
    {
        var bps = BytesPerSample(kind);
        var count = Math.Min(source.Length, destination.Length / bps);
        switch (kind)
        {
            case SampleKind.Float32:
                for (int i = 0; i < count; i++) BinaryPrimitives.WriteSingleLittleEndian(destination.Slice(i * 4), source[i]);
                break;
            case SampleKind.Pcm16:
                for (int i = 0; i < count; i++)
                    BinaryPrimitives.WriteInt16LittleEndian(destination.Slice(i * 2), (short)Math.Clamp(source[i] * 32768f, short.MinValue, short.MaxValue));
                break;
            case SampleKind.Pcm24:
                for (int i = 0; i < count; i++)
                {
                    var v = (int)Math.Clamp(source[i] * 8388608f, -8388608f, 8388607f);
                    var d = destination.Slice(i * 3);
                    d[0] = (byte)v;
                    d[1] = (byte)(v >> 8);
                    d[2] = (byte)(v >> 16);
                }
                break;
            case SampleKind.Pcm32:
                for (int i = 0; i < count; i++)
                    BinaryPrimitives.WriteInt32LittleEndian(destination.Slice(i * 4), (int)Math.Clamp(source[i] * 2147483648.0, int.MinValue, int.MaxValue));
                break;
            default:
                destination.Slice(0, count * bps).Clear();
                break;
        }
        return count;
    }
}
