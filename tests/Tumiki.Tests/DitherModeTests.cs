// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Buffers.Binary;
using System.Text.Json.Nodes;
using NAudio.Wave;
using Tumiki.Audio.Devices;
using Tumiki.Audio.Nodes;
using Tumiki.Core.Devices;
using Tumiki.Core.Project;

namespace Tumiki.Tests;

/// <summary>TPDF 以外のディザ (白色の別の分布、ノイズシェーピング) と、無音のときに止める設定。</summary>
public sealed class DitherModeTests
{
    public static TheoryData<AudioDitherMode> AllModes => [.. Enum.GetValues<AudioDitherMode>()];
    public static TheoryData<AudioDitherMode> ShapedModes => [.. Enum.GetValues<AudioDitherMode>().Where(DitherCatalog.IsShaped)];

    [Theory]
    [MemberData(nameof(AllModes))]
    public void 方式と無音の設定を保存して読み戻せる(AudioDitherMode mode)
    {
        var document = new ProjectDocument { Audio = new AudioSettings { Dither = mode, MuteDitherOnSilence = true } };
        var loaded = ProjectDocument.FromJson(document.ToJson()).Audio;
        Assert.Equal(mode, loaded.Dither);
        Assert.True(loaded.MuteDitherOnSilence);
        Assert.False(ProjectDocument.FromJson("{\"audio\":{}}").Audio.MuteDitherOnSilence);

        var options = RecordingOptions.FromJson(new JsonObject { ["dither"] = mode.ToString(), ["muteDitherOnSilence"] = true });
        Assert.Equal(mode, options.Dither);
        Assert.True(options.MuteDitherOnSilence);
        Assert.False(RecordingOptions.FromJson(new JsonObject()).MuteDitherOnSilence);
    }

    [Fact]
    public void マスターに合わせる録音は無音の設定もマスターに合わせる()
    {
        var master = new RecordingMasterSettings(48000, AudioBitDepth.Pcm16, AudioDitherMode.Shibata, MuteDitherOnSilence: true);
        var follow = new RecordingOptions(FollowMasterDither: true, MuteDitherOnSilence: false);
        Assert.Equal(AudioDitherMode.Shibata, follow.ResolveDither(master));
        Assert.True(follow.ResolveMuteDitherOnSilence(master));
        var own = new RecordingOptions(Dither: AudioDitherMode.Rpdf, MuteDitherOnSilence: false);
        Assert.Equal(AudioDitherMode.Rpdf, own.ResolveDither(master));
        Assert.False(own.ResolveMuteDitherOnSilence(master));
    }

    [Fact]
    public void 選択欄の並びと係数のあるサンプルレート()
    {
        // 画面は [0] を「なし」、[1] を TPDF (古い「自動」の見せ先) として使う。
        Assert.Equal(AudioDitherMode.None, DitherCatalog.Selectable[0]);
        Assert.Equal(AudioDitherMode.Tpdf, DitherCatalog.Selectable[1]);
        Assert.DoesNotContain(AudioDitherMode.Auto, DitherCatalog.Selectable);
        Assert.Equal(Enum.GetValues<AudioDitherMode>().Length - 1, DitherCatalog.Selectable.Distinct().Count());

        Assert.True(DitherCatalog.IsAvailable(AudioDitherMode.Lipshitz, 44100));
        Assert.False(DitherCatalog.IsAvailable(AudioDitherMode.Lipshitz, 48000));
        Assert.True(DitherCatalog.IsAvailable(AudioDitherMode.FWeighted, 44100));
        Assert.True(DitherCatalog.IsAvailable(AudioDitherMode.FWeighted, 48000));
        Assert.True(DitherCatalog.IsAvailable(AudioDitherMode.Shibata, 22050));
        Assert.False(DitherCatalog.IsAvailable(AudioDitherMode.Shibata, 96000));
        Assert.True(DitherCatalog.IsAvailable(AudioDitherMode.ShibataLow, 48000));
        Assert.False(DitherCatalog.IsAvailable(AudioDitherMode.ShibataHigh, 48000));
        Assert.True(DitherCatalog.IsAvailable(AudioDitherMode.ShapedFirstOrder, 192000));
        Assert.True(DitherCatalog.IsAvailable(AudioDitherMode.Rpdf, 192000));
        // 44.1 kHz と 48 kHz の両方の係数があるものは、近い方を使う。
        Assert.NotSame(DitherCatalog.Coefficients(AudioDitherMode.Shibata, 44100), DitherCatalog.Coefficients(AudioDitherMode.Shibata, 48000));
    }

    [Theory]
    [MemberData(nameof(AllModes))]
    public void どの方式もブロックを分割してもチャンネル別変換でも同じ結果になる(AudioDitherMode mode)
    {
        const int channels = 3;
        const int frames = 4096;
        var source = Enumerable.Range(0, frames * channels).Select(index => (float)(Math.Sin(index * 0.019) * 0.75)).ToArray();
        // 無音で止める動きも同じになることを確かめるため、途中に 0 の区間を入れる。
        source.AsSpan(1000 * channels, 1500 * channels).Clear();
        foreach (var bits in new[] { 16, 24 })
        {
            var format = new WaveFormat(44100, bits, channels);
            var whole = new PcmOutputConverter(format, mode, 42, muteOnSilence: true);
            var split = new PcmOutputConverter(format, mode, 42, muteOnSilence: true);
            var planar = new PcmOutputConverter(format, mode, 42, muteOnSilence: true);
            var size = whole.BytesPerSample;
            var expected = new byte[source.Length * size];
            var actual = new byte[expected.Length];
            whole.ConvertInterleaved(source, expected);
            for (int offset = 0; offset < frames;)
            {
                var count = Math.Min(37, frames - offset);
                split.ConvertInterleaved(source.AsSpan(offset * channels, count * channels),
                    actual.AsSpan(offset * channels * size, count * channels * size));
                offset += count;
            }
            Assert.Equal(expected, actual);
            for (int channel = 0; channel < channels; channel++)
            {
                var native = new byte[frames * size];
                planar.ConvertChannel(source, channel, native);
                for (int frame = 0; frame < frames; frame++)
                    Assert.True(native.AsSpan(frame * size, size).SequenceEqual(expected.AsSpan((frame * channels + channel) * size, size)));
            }
        }
    }

    [Theory]
    [MemberData(nameof(AllModes))]
    public void floatと有効32bitにはどの方式もかけない(AudioDitherMode mode)
    {
        Assert.False(new PcmOutputConverter(WaveFormat.CreateIeeeFloatWaveFormat(44100, 2), mode, 1).DitherEnabled);
        Assert.False(new PcmOutputConverter(new WaveFormat(44100, 32, 2), mode, 1).DitherEnabled);
        Assert.Equal(mode != AudioDitherMode.None, new PcmOutputConverter(new WaveFormat(44100, 16, 2), mode, 1).DitherEnabled);
    }

    [Theory]
    [MemberData(nameof(AllModes))]
    public void どの方式もコールバック内でメモリを確保しない(AudioDitherMode mode)
    {
        var converter = new PcmOutputConverter(new WaveFormat(44100, 16, 2), mode, 42, muteOnSilence: true);
        var source = Enumerable.Range(0, 2048).Select(index => index < 1024 ? 0f : (float)Math.Sin(index * 0.05) * 0.5f).ToArray();
        var output = new byte[source.Length * converter.BytesPerSample];
        for (int iteration = 0; iteration < 100; iteration++) converter.ConvertInterleaved(source, output);
        var before = GC.GetAllocatedBytesForCurrentThread();
        for (int iteration = 0; iteration < 1000; iteration++) converter.ConvertInterleaved(source, output);
        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
    }

    [Theory]
    [MemberData(nameof(AllModes))]
    public void LSB未満の信号の平均値を保つ(AudioDitherMode mode)
    {
        if (mode == AudioDitherMode.None) return;
        const int frames = 200000;
        var source = Enumerable.Repeat((float)(0.25 / 32768), frames).ToArray();
        var converter = new PcmOutputConverter(new WaveFormat(44100, 16, 1), mode, 42);
        var bytes = new byte[frames * 2];
        converter.ConvertInterleaved(source, bytes);
        Assert.InRange(Decode16(bytes).Average(), 0.23, 0.27);
    }

    [Fact]
    public void RPDFは1LSB幅でガウスは標準偏差が半LSBほど()
    {
        const int frames = 200000;
        var quarter = Enumerable.Repeat((float)(0.25 / 32768), frames).ToArray();
        var rpdf = Convert(new PcmOutputConverter(new WaveFormat(44100, 16, 1), AudioDitherMode.Rpdf, 42), quarter);
        // ±0.5 LSB の雑音なので、0.25 LSB の信号は 0 か 1 にしかならない。
        Assert.All(rpdf, value => Assert.InRange(value, 0, 1));

        var gaussian = Convert(new PcmOutputConverter(new WaveFormat(44100, 16, 1), AudioDitherMode.Gaussian, 42), new float[frames]);
        Assert.All(gaussian, value => Assert.InRange(value, -2, 2));
        // 雑音 0.25 + 丸め 1/12 ≒ 0.33。
        Assert.InRange(gaussian.Average(v => (double)v * v), 0.29, 0.37);
    }

    [Fact]
    public void 高域寄りTPDFは隣り合う値が逆向きに相関する()
    {
        const int frames = 200000;
        var source = new float[frames];
        var tpdf = Convert(new PcmOutputConverter(new WaveFormat(44100, 16, 1), AudioDitherMode.Tpdf, 42), source);
        var highPass = Convert(new PcmOutputConverter(new WaveFormat(44100, 16, 1), AudioDitherMode.TpdfHighPass, 42), source);
        Assert.All(highPass, value => Assert.InRange(value, -1, 1));
        Assert.InRange(LagOneCorrelation(tpdf), -0.02, 0.02);
        Assert.True(LagOneCorrelation(highPass) < -0.2, $"相関 {LagOneCorrelation(highPass)}");
    }

    [Theory]
    [MemberData(nameof(ShapedModes))]
    public void ノイズシェーピングは耳の感度が高い帯域の雑音をTPDFより下げる(AudioDitherMode mode)
    {
        const int frames = 1 << 18;
        var source = new float[frames];
        var tpdf = Convert(new PcmOutputConverter(new WaveFormat(44100, 16, 1), AudioDitherMode.Tpdf, 42), source);
        var shaped = Convert(new PcmOutputConverter(new WaveFormat(44100, 16, 1), mode, 42), source);
        // 3 kHz 付近 (耳の感度がいちばん高い帯域) の雑音の強さを比べる。
        var ratio = BandPower(shaped, 44100, 3000) / BandPower(tpdf, 44100, 3000);
        Assert.True(ratio < 0.5, $"{mode}: 3 kHz の雑音の比 {ratio:0.###}");
        // 高域へ寄せた分、全体の雑音は増える (シェーピングがかかっていること)。
        Assert.True(shaped.Average(v => (double)v * v) > tpdf.Average(v => (double)v * v));
    }

    [Theory]
    [InlineData(AudioDitherMode.Lipshitz, 48000)]
    [InlineData(AudioDitherMode.FWeighted, 96000)]
    [InlineData(AudioDitherMode.Shibata, 96000)]
    [InlineData(AudioDitherMode.ShibataHigh, 48000)]
    public void 係数のないサンプルレートではTPDFにして表示で知らせる(AudioDitherMode mode, int rate)
    {
        var source = Enumerable.Range(0, 4096).Select(index => (float)(Math.Sin(index * 0.03) * 0.001)).ToArray();
        var converter = new PcmOutputConverter(new WaveFormat(rate, 16, 1), mode, 42);
        var reference = new PcmOutputConverter(new WaveFormat(rate, 16, 1), AudioDitherMode.Tpdf, 42);
        Assert.Equal(Convert(reference, source), Convert(converter, source));
        Assert.StartsWith("TPDF", converter.DitherDescription);
        Assert.Contains("使えません", converter.DitherDescription);
        Assert.Contains(DitherCatalog.Name(mode), converter.DitherDescription);
    }

    [Theory]
    [MemberData(nameof(ShapedModes))]
    public void フルスケールでクリップしても誤差が膨らみ続けない(AudioDitherMode mode)
    {
        const int frames = 44100;
        // 前半はクリップするほど大きく、後半は小さい正弦波。後半で元の信号に戻ることを確かめる。
        var source = Enumerable.Range(0, frames).Select(index => (float)(Math.Sin(2 * Math.PI * 1000 * index / 44100.0) * (index < frames / 2 ? 1.2 : 0.1))).ToArray();
        var output = Convert(new PcmOutputConverter(new WaveFormat(44100, 16, 1), mode, 42), source);
        double error = 0;
        for (int index = frames * 3 / 4; index < frames; index++) error += Math.Abs(output[index] - source[index] * 32768.0);
        // 雑音の分 (高域に寄せた雑音は数十 LSB になることもある) を超えて、ずれが残らない。
        Assert.InRange(error / (frames / 4), 0, 64);
    }

    [Theory]
    [InlineData(AudioDitherMode.Tpdf)]
    [InlineData(AudioDitherMode.Shibata)]
    [InlineData(AudioDitherMode.ShapedFirstOrder)]
    public void 無音で止める設定では0が続くと厳密に0を出し信号が来るとすぐ戻る(AudioDitherMode mode)
    {
        const int silent = 5000;
        var source = new float[silent + 2000];
        for (int index = silent; index < source.Length; index++) source[index] = (float)(0.25 / 32768);
        var muted = new PcmOutputConverter(new WaveFormat(44100, 16, 1), mode, 42, muteOnSilence: true);
        var output = Convert(muted, source);
        Assert.Contains(output.Take(PcmOutputConverter.SilenceSamples - 1), value => value != 0);
        Assert.All(output.Skip(PcmOutputConverter.SilenceSamples - 1).Take(silent - PcmOutputConverter.SilenceSamples + 1), value => Assert.Equal(0, value));
        Assert.Contains(output.Skip(silent).Take(100), value => value != 0);
        Assert.EndsWith("無音で停止", muted.DitherDescription);

        // 設定しなければ、0 の間もディザをかけ続ける。
        var always = Convert(new PcmOutputConverter(new WaveFormat(44100, 16, 1), mode, 42), source);
        Assert.Contains(always.Skip(silent - 1000).Take(1000), value => value != 0);
    }

    [Fact]
    public void 出力の変換に無音の設定が届く()
    {
        var bus = new OutputBus(2, 256, 4096);
        bus.Ring.Write(new float[4096]);
        var provider = new BusWaveProvider(bus, new WaveFormat(44100, 16, 2), null, 0, AudioDitherMode.Shibata, muteDitherOnSilence: true);
        var output = new byte[4096 * 4];
        provider.Read(output);
        Assert.All(output.AsSpan(PcmOutputConverter.SilenceSamples * 4).ToArray(), value => Assert.Equal(0, value));
        Assert.Equal("ノイズシェーピング Shibata、無音で停止", provider.DitherDescription);
    }

    static long[] Convert(PcmOutputConverter converter, float[] source)
    {
        var bytes = new byte[source.Length * converter.BytesPerSample];
        converter.ConvertInterleaved(source, bytes);
        return Decode16(bytes);
    }

    static long[] Decode16(byte[] bytes)
    {
        var values = new long[bytes.Length / 2];
        for (int index = 0; index < values.Length; index++) values[index] = BinaryPrimitives.ReadInt16LittleEndian(bytes.AsSpan(index * 2, 2));
        return values;
    }

    static double LagOneCorrelation(long[] values)
    {
        double same = 0, next = 0;
        for (int index = 0; index + 1 < values.Length; index++)
        {
            same += values[index] * (double)values[index];
            next += values[index] * (double)values[index + 1];
        }
        return next / same;
    }

    /// <summary>1024 点ずつハン窓をかけ、指定した周波数の強さを平均する (Welch 法を 1 点だけ求めたもの)。</summary>
    static double BandPower(long[] values, int sampleRate, double frequency)
    {
        const int size = 1024;
        var omega = 2 * Math.PI * frequency / sampleRate;
        double total = 0;
        int segments = 0;
        for (int start = 0; start + size <= values.Length; start += size / 2, segments++)
        {
            double re = 0, im = 0;
            for (int n = 0; n < size; n++)
            {
                var w = 0.5 - 0.5 * Math.Cos(2 * Math.PI * n / (size - 1));
                re += values[start + n] * w * Math.Cos(omega * n);
                im -= values[start + n] * w * Math.Sin(omega * n);
            }
            total += re * re + im * im;
        }
        return total / segments;
    }
}
