// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Buffers.Binary;
using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using NAudio.Wave.Asio;
using Tumiki.Audio.Devices;
using Tumiki.Audio.Session;
using Tumiki.Core.Devices;
using Tumiki.Core.Project;

namespace Tumiki.Tests;

[Collection("Plugins")]
public sealed class DitherTests
{
    [Theory]
    [InlineData(AudioDitherMode.Auto)]
    [InlineData(AudioDitherMode.None)]
    [InlineData(AudioDitherMode.Tpdf)]
    public void 設定を保存して読み戻し古いプロジェクトは自動になる(AudioDitherMode mode)
    {
        var document = new ProjectDocument { Audio = new AudioSettings { Dither = mode } };
        Assert.Equal(mode, ProjectDocument.FromJson(document.ToJson()).Audio.Dither);
        Assert.Equal(AudioDitherMode.Auto, ProjectDocument.FromJson("{\"audio\":{}}").Audio.Dither);
    }

    [Theory]
    [InlineData(AudioBitDepth.Auto, true)]
    [InlineData(AudioBitDepth.Pcm16, true)]
    [InlineData(AudioBitDepth.Pcm24, true)]
    [InlineData(AudioBitDepth.Pcm32, false)]
    [InlineData(AudioBitDepth.Float32, false)]
    public void 画面のディザ選択欄はfloatと32bitPCMでは無効にする(AudioBitDepth depth, bool applies)
    {
        Assert.Equal(applies, DitherRules.AppliesTo(depth));
        // 自動以外は、実際の変換器の判定と一致させる。
        if (depth != AudioBitDepth.Auto)
            Assert.Equal(applies, new PcmOutputConverter(AudioSampleFormats.Create(48000, 2, depth), AudioDitherMode.Tpdf).DitherEnabled);
    }

    [Theory]
    [InlineData(AudioDitherMode.Auto, true)]
    [InlineData(AudioDitherMode.None, false)]
    [InlineData(AudioDitherMode.Tpdf, true)]
    public void PCMでだけディザーを有効にしfloatのビット列は変えない(AudioDitherMode mode, bool enabled)
    {
        var pcm = new PcmOutputConverter(new WaveFormat(48000, 16, 1), mode, 1);
        Assert.Equal(enabled, pcm.DitherEnabled);
        var converter = new PcmOutputConverter(WaveFormat.CreateIeeeFloatWaveFormat(48000, 1), mode, 1);
        float[] source = [0f, -0f, 0.5f, -1f, 1.5f, float.NaN, float.PositiveInfinity];
        var bytes = new byte[source.Length * 4];
        converter.ConvertInterleaved(source, bytes);
        Assert.False(converter.DitherEnabled);
        Assert.Equal("なし", converter.DitherDescription);
        Assert.Equal(MemoryMarshal.AsBytes(source.AsSpan()).ToArray(), bytes);
    }

    [Theory]
    [InlineData(AudioDitherMode.Auto)]
    [InlineData(AudioDitherMode.None)]
    [InlineData(AudioDitherMode.Tpdf)]
    public void 有効32bitのPCMでは設定によらずディザーを加えない(AudioDitherMode mode)
    {
        float[] source = [0f, 0.5f, -0.5f, 1f, -1f, 1e-10f, -1e-10f];
        foreach (var format in new WaveFormat[] { new WaveFormat(48000, 32, 1), new WaveFormatExtensible(48000, 32, 1, false, 32, 4) })
        {
            var converter = new PcmOutputConverter(format, mode, 42);
            var reference = new PcmOutputConverter(format, AudioDitherMode.None);
            var actual = new byte[source.Length * 4];
            var expected = new byte[actual.Length];
            converter.ConvertInterleaved(source, actual);
            reference.ConvertInterleaved(source, expected);
            Assert.False(converter.DitherEnabled);
            Assert.Equal("なし", converter.DitherDescription);
            Assert.Equal(expected, actual);
        }
    }

    [Theory]
    [InlineData(16)]
    [InlineData(24)]
    [InlineData(32)]
    public void ディザーなしは最近傍丸めを使い最大最小と非数も安全に扱う(int bits)
    {
        var scale = Math.ScaleB(1.0, bits - 1);
        float[] source = [(float)(0.49 / scale), (float)(0.51 / scale), (float)(-0.49 / scale), (float)(-0.51 / scale),
            (float)(0.5 / scale), (float)(1.5 / scale), (float)(-0.5 / scale), (float)(-1.5 / scale),
            1f, -1f, 2f, -2f, float.NaN, float.PositiveInfinity, float.NegativeInfinity];
        var converter = new PcmOutputConverter(new WaveFormat(48000, bits, 1), AudioDitherMode.None);
        var bytes = new byte[source.Length * converter.BytesPerSample];
        converter.ConvertInterleaved(source, bytes);
        long maximum = (1L << (bits - 1)) - 1;
        long minimum = -(1L << (bits - 1));
        long[] expected = [0, 1, 0, -1, 0, 2, 0, -2, maximum, minimum, maximum, minimum, 0, maximum, minimum];
        Assert.Equal(expected, Decode(bytes, converter.BytesPerSample));
    }

    [Theory]
    [InlineData(AudioDitherMode.Auto)]
    [InlineData(AudioDitherMode.None)]
    [InlineData(AudioDitherMode.Tpdf)]
    public void 有効24bitを32bitに格納すると下位8bitは常にゼロになる(AudioDitherMode mode)
    {
        float[] source = [0, 0.12345f, -0.12345f, 1f, -1f, 0.00000001f];
        var packed = new PcmOutputConverter(new WaveFormat(48000, 24, 1), mode, 123);
        var padded = new PcmOutputConverter(new WaveFormatExtensible(48000, 32, 1, false, 24, 4), mode, 123);
        var packedBytes = new byte[source.Length * 3];
        var paddedBytes = new byte[source.Length * 4];
        packed.ConvertInterleaved(source, packedBytes);
        padded.ConvertInterleaved(source, paddedBytes);
        var packedValues = Decode(packedBytes, 3);
        var paddedValues = Decode(paddedBytes, 4);
        for (int index = 0; index < source.Length; index++)
        {
            Assert.Equal(0, paddedValues[index] & 255);
            Assert.Equal(packedValues[index], paddedValues[index] >> 8);
        }
    }

    [Theory]
    [InlineData(16)]
    [InlineData(24)]
    [InlineData(32)]
    public void ブロックを分割してもASIOのチャンネル別変換でも同じ結果になる(int bits)
    {
        const int channels = 3;
        const int frames = 4096;
        var source = Enumerable.Range(0, frames * channels).Select(index => (float)(Math.Sin(index * 0.019) * 0.75)).ToArray();
        var format = new WaveFormat(48000, bits, channels);
        var whole = new PcmOutputConverter(format, AudioDitherMode.Tpdf, 42);
        var split = new PcmOutputConverter(format, AudioDitherMode.Tpdf, 42);
        var planar = new PcmOutputConverter(format, AudioDitherMode.Tpdf, 42);
        var expected = new byte[source.Length * whole.BytesPerSample];
        var actual = new byte[expected.Length];
        whole.ConvertInterleaved(source, expected);
        for (int offset = 0; offset < frames;)
        {
            var count = Math.Min(37, frames - offset);
            split.ConvertInterleaved(source.AsSpan(offset * channels, count * channels),
                actual.AsSpan(offset * channels * whole.BytesPerSample, count * channels * whole.BytesPerSample));
            offset += count;
        }
        Assert.Equal(expected, actual);
        for (int channel = 0; channel < channels; channel++)
        {
            var native = new byte[frames * whole.BytesPerSample];
            planar.ConvertChannel(source, channel, native);
            for (int frame = 0; frame < frames; frame++)
                Assert.True(native.AsSpan(frame * whole.BytesPerSample, whole.BytesPerSample)
                    .SequenceEqual(expected.AsSpan((frame * channels + channel) * whole.BytesPerSample, whole.BytesPerSample)));
        }
    }

    [Fact]
    public void 無音のTPDFは平均ゼロで分散が適切でチャンネル間の相関が小さい()
    {
        const int frames = 200000;
        var converter = new PcmOutputConverter(new WaveFormat(48000, 16, 2), AudioDitherMode.Tpdf, 42);
        var bytes = new byte[frames * 4];
        converter.ConvertInterleaved(new float[frames * 2], bytes);
        var values = Decode(bytes, 2);
        double sum = 0;
        double squares = 0;
        double cross = 0;
        for (int frame = 0; frame < frames; frame++)
        {
            var left = values[frame * 2];
            var right = values[frame * 2 + 1];
            Assert.InRange(left, -1, 1);
            Assert.InRange(right, -1, 1);
            sum += left + right;
            squares += left * left + right * right;
            cross += left * right;
        }
        Assert.InRange(sum / (frames * 2), -0.01, 0.01);
        Assert.InRange(squares / (frames * 2), 0.24, 0.26);
        Assert.InRange(cross / frames, -0.005, 0.005);
    }

    [Theory]
    [InlineData(16)]
    [InlineData(24)]
    public void LSB未満の信号も平均値を保ちdoubleでディザーを加算する(int bits)
    {
        const int frames = 100000;
        var scale = Math.ScaleB(1.0, bits - 1);
        var source = Enumerable.Repeat((float)(0.25 / scale), frames).ToArray();
        var converter = new PcmOutputConverter(new WaveFormat(48000, bits, 1), AudioDitherMode.Tpdf, 42);
        var bytes = new byte[frames * converter.BytesPerSample];
        converter.ConvertInterleaved(source, bytes);
        Assert.InRange(Decode(bytes, converter.BytesPerSample).Average(), 0.24, 0.26);
    }

    [Fact]
    public void 低レベルの正弦波は切り捨てられず振幅を保つ()
    {
        const int frames = 96000;
        var source = Enumerable.Range(0, frames).Select(frame => (float)(Math.Sin(2 * Math.PI * frame / 48) * 0.3 / 32768)).ToArray();
        var converter = new PcmOutputConverter(new WaveFormat(48000, 16, 1), AudioDitherMode.Tpdf, 42);
        var bytes = new byte[frames * 2];
        converter.ConvertInterleaved(source, bytes);
        var values = Decode(bytes, 2);
        double projection = 0;
        for (int frame = 0; frame < frames; frame++) projection += values[frame] * Math.Sin(2 * Math.PI * frame / 48);
        Assert.InRange(projection / (frames * 0.3 / 2), 0.96, 1.04);
    }

    [Theory]
    [InlineData(16)]
    [InlineData(24)]
    [InlineData(32)]
    public void コールバック内の変換はメモリを確保しない(int bits)
    {
        var converter = new PcmOutputConverter(new WaveFormat(192000, bits, 2), AudioDitherMode.Auto, 42);
        var source = new float[2048];
        var output = new byte[source.Length * converter.BytesPerSample];
        for (int iteration = 0; iteration < 100; iteration++) converter.ConvertInterleaved(source, output);
        var before = GC.GetAllocatedBytesForCurrentThread();
        for (int iteration = 0; iteration < 1000; iteration++) converter.ConvertInterleaved(source, output);
        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
    }

    [Theory]
    [InlineData(16)]
    [InlineData(24)]
    [InlineData(32)]
    public void バッファ不足分と端数はディザーを加えずゼロで埋める(int bits)
    {
        var bus = new OutputBus(2, 256, 2048);
        bus.Ring.Write(new float[2048]);
        var provider = new BusWaveProvider(bus, new WaveFormat(48000, bits, 2), null, 0);
        var bytesPerFrame = bits / 8 * 2;
        var output = Enumerable.Repeat((byte)0xcc, 1100 * bytesPerFrame + 1).ToArray();
        Assert.Equal(output.Length, provider.Read(output));
        if (bits < 32)
            Assert.Contains(output.AsSpan(0, 1024 * bytesPerFrame).ToArray(), value => value != 0);
        else
            Assert.All(output.AsSpan(0, 1024 * bytesPerFrame).ToArray(), value => Assert.Equal(0, value));
        Assert.All(output.AsSpan(1024 * bytesPerFrame).ToArray(), value => Assert.Equal(0, value));
        Assert.Equal(bits < 32 ? "TPDF" : "なし", provider.DitherDescription);
    }

    [Theory]
    [InlineData(AsioSampleType.Int16LSB, 16)]
    [InlineData(AsioSampleType.Int24LSB, 24)]
    [InlineData(AsioSampleType.Int32LSB, 32)]
    [InlineData(AsioSampleType.Float32LSB, 32)]
    public void ASIOのネイティブ形式も共通変換器で扱える(AsioSampleType native, int bits)
    {
        var format = AudioSampleFormats.FromAsio(48000, 2, native);
        var converter = new PcmOutputConverter(format, AudioDitherMode.Auto);
        Assert.Equal(bits, format.BitsPerSample);
        Assert.Equal(bits < 32, converter.DitherEnabled);
    }

    [Theory]
    [InlineData(AudioDitherMode.Auto, AudioBitDepth.Pcm16, "TPDF")]
    [InlineData(AudioDitherMode.None, AudioBitDepth.Pcm16, "なし")]
    [InlineData(AudioDitherMode.Tpdf, AudioBitDepth.Pcm16, "TPDF")]
    [InlineData(AudioDitherMode.Auto, AudioBitDepth.Float32, "なし")]
    [InlineData(AudioDitherMode.Tpdf, AudioBitDepth.Float32, "なし")]
    [Trait("Category", "Hardware")]
    public void 実機の出力状態は設定と実際の形式に追従する(AudioDitherMode mode, AudioBitDepth depth, string expected)
    {
        Assert.SkipUnless(Environment.GetEnvironmentVariable("TUMIKI_TEST_WASAPI_OUTPUT") == "1", "実機確認時のみ実行します");
        using var enumerator = new MMDeviceEnumerator();
        Assert.SkipUnless(enumerator.HasDefaultAudioEndpoint(DataFlow.Render, Role.Console), "既定の出力がありません");
        using var device = enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Console);
        var master = new AudioDeviceRef(AudioApi.WasapiShared, device.ID, device.FriendlyName);
        using var session = new GraphSession();
        session.ApplySettings(new AudioSettings { MasterDevice = master, BitDepth = depth, Dither = mode });
        Assert.True(session.Start(), session.LastError);
        Assert.Equal(expected, session.GetDeviceOutputDither(master));
        Assert.Equal(expected, session.GetDeviceOutputDither(null));
        Assert.True(SpinWait.SpinUntil(() => session.Engine.BlockCounter > 0, 3000));
        Assert.Empty(session.DeviceStatuses);
        session.Stop();
        Assert.Null(session.GetDeviceOutputDither(master));
    }

    static long[] Decode(byte[] bytes, int bytesPerSample)
    {
        var values = new long[bytes.Length / bytesPerSample];
        for (int index = 0; index < values.Length; index++)
        {
            var sample = bytes.AsSpan(index * bytesPerSample, bytesPerSample);
            values[index] = bytesPerSample switch
            {
                2 => BinaryPrimitives.ReadInt16LittleEndian(sample),
                3 => (sample[0] | sample[1] << 8 | sample[2] << 16) << 8 >> 8,
                4 => BinaryPrimitives.ReadInt32LittleEndian(sample),
                _ => throw new ArgumentOutOfRangeException(nameof(bytesPerSample)),
            };
        }
        return values;
    }
}
