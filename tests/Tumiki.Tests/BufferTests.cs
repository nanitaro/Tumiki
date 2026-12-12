// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using NAudio.Wave;
using NAudio.Wave.Asio;
using Tumiki.Audio.Devices;
using Tumiki.Audio.Engine;

namespace Tumiki.Tests;

public class BufferTests
{
    [Fact]
    public void リングバッファは折り返しても順番を保つ()
    {
        var ring = new AudioRingBuffer(channels: 2, capacityFrames: 4);
        var read = new float[6];

        ring.Write([1, 1, 2, 2, 3, 3]);
        ring.Read(read.AsSpan(0, 4));
        ring.Write([4, 4, 5, 5, 6, 6]);

        Assert.Equal(4, ring.AvailableFrames);
        ring.Read(read);
        Assert.Equal([3, 3, 4, 4, 5, 5], read);
    }

    [Fact]
    public void リングバッファは足りない分を0で埋め_あふれた分を捨てる()
    {
        var ring = new AudioRingBuffer(channels: 1, capacityFrames: 3);

        Assert.Equal(3, ring.Write([1, 2, 3, 4, 5]));
        var read = new float[5];
        Assert.Equal(3, ring.Read(read));
        Assert.Equal([1, 2, 3, 0, 0], read);
    }

    [Fact]
    public void リングバッファは古いデータを捨てて遅延を抑える()
    {
        var ring = new AudioRingBuffer(channels: 1, capacityFrames: 8);
        ring.Write([1, 2, 3, 4, 5, 6]);

        Assert.Equal(4, ring.TrimTo(2));
        var read = new float[2];
        ring.Read(read);
        Assert.Equal([5, 6], read);
    }

    [Theory]
    [InlineData(SampleConverter.SampleKind.Float32, 1e-7)]
    [InlineData(SampleConverter.SampleKind.Pcm16, 1.0 / 32768)]
    [InlineData(SampleConverter.SampleKind.Pcm24, 1.0 / 8388608)]
    [InlineData(SampleConverter.SampleKind.Pcm32, 1e-6)]
    public void サンプル形式の変換は往復で値を保つ(SampleConverter.SampleKind kind, double tolerance)
    {
        float[] source = [0f, 0.5f, -0.5f, 0.999f, -1f, 0.123f];
        var bytes = new byte[source.Length * SampleConverter.BytesPerSample(kind)];
        var back = new float[source.Length];

        SampleConverter.FromFloat(source, kind, bytes);
        SampleConverter.ToFloat(bytes, kind, back);

        for (int i = 0; i < source.Length; i++) Assert.Equal(source[i], back[i], tolerance);
    }

    [Fact]
    public void サンプル形式を判定する()
    {
        Assert.Equal(SampleConverter.SampleKind.Float32, SampleConverter.GetKind(WaveFormat.CreateIeeeFloatWaveFormat(48000, 2)));
        Assert.Equal(SampleConverter.SampleKind.Pcm16, SampleConverter.GetKind(new WaveFormat(48000, 16, 2)));
        Assert.Equal(SampleConverter.SampleKind.Pcm24, SampleConverter.GetKind(new WaveFormatExtensible(48000, 24, 2)));
    }

    [Theory]
    [InlineData(16)]
    [InlineData(24)]
    [InlineData(32)]
    public void 出力形式の表示はPCMとfloatを区別する(int bits)
    {
        Assert.Equal($"{bits}bit PCM", SampleConverter.DescribeFormat(new WaveFormat(48000, bits, 2)));
        Assert.Equal($"{bits}bit PCM", SampleConverter.DescribeFormat(new WaveFormatExtensible(48000, bits, 2, false, bits, 3)));
        Assert.Equal("32bit float", SampleConverter.DescribeFormat(WaveFormat.CreateIeeeFloatWaveFormat(48000, 2)));
        Assert.Equal("32bit float", SampleConverter.DescribeFormat(new WaveFormatExtensible(48000, 32, 2)));
    }

    [Fact]
    public void 有効ビット数と格納サイズが違う場合は両方表示する()
    {
        var format = new WaveFormatExtensible(48000, 32, 2, false, 24, 3);
        Assert.Equal("24bit PCM (32bit格納)", SampleConverter.DescribeFormat(format));
    }

    [Theory]
    [InlineData(AsioSampleType.Int16LSB, "16bit PCM")]
    [InlineData(AsioSampleType.Int24LSB, "24bit PCM")]
    [InlineData(AsioSampleType.Int32LSB, "32bit PCM")]
    [InlineData(AsioSampleType.Float32LSB, "32bit float")]
    public void ASIOの形式はドライバのビット深度を表示する(AsioSampleType format, string expected) =>
        Assert.Equal(expected, SampleConverter.DescribeFormat(format));

    [Fact]
    public void MIDIバッファの並べ替えは同じオフセットの順番を保つ()
    {
        var buffer = new MidiBuffer();
        buffer.Add(new MidiMessage(5, 0x90, 1, 1));
        buffer.Add(new MidiMessage(0, 0x90, 2, 1));
        buffer.Add(new MidiMessage(5, 0x90, 3, 1));
        buffer.Add(new MidiMessage(0, 0x90, 4, 1));

        buffer.SortByOffset();

        Assert.Equal([2, 4, 1, 3], buffer.Messages.ToArray().Select(m => (int)m.Data1));
    }

    [Fact]
    public void MIDIバッファは容量を超えた分を数えて捨てる()
    {
        var buffer = new MidiBuffer(capacity: 2);
        buffer.Add(new MidiMessage(0, 0x90, 1, 1));
        buffer.Add(new MidiMessage(0, 0x90, 2, 1));

        Assert.False(buffer.Add(new MidiMessage(0, 0x90, 3, 1)));
        Assert.Equal(2, buffer.Count);
        Assert.Equal(1, buffer.Dropped);
    }

    [Theory]
    // 1 秒 = 1000 ティック、48000 Hz、480 フレームのブロック (= 10 ティック)。ブロック開始は 1000 ティック。
    [InlineData(990, 0)]    // 1 ブロック前の開始時刻 → 先頭
    [InlineData(995, 240)]  // その中間 → ブロックの中間
    [InlineData(999, 432)]
    [InlineData(900, 0)]    // もっと前 → 先頭に詰める
    [InlineData(1000, 479)] // ブロック開始と同時 → 末尾
    public void MIDIの到着時刻をブロック内の位置に変換する(long ticks, int expected)
    {
        Assert.Equal(expected, MidiTiming.OffsetFor(ticks, blockStart: 1000, frames: 480, sampleRate: 48000, ticksPerSecond: 1000));
    }
}
