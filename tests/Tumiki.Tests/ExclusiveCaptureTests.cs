// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using NAudio.CoreAudioApi;
using NAudio.Wave;
using Tumiki.Audio.Devices;
using Tumiki.Core.Devices;

namespace Tumiki.Tests;

[Collection("Plugins")]
public sealed class ExclusiveCaptureTests
{
    [Theory]
    [InlineData(1, 4)]
    [InlineData(2, 3)]
    [InlineData(6, 1551)]
    public void 候補はレートとチャンネル数を維持し_PCMと拡張形式を含む(int channels, int mask)
    {
        var mix = new WaveFormatExtensible(44100, 32, channels, true, 32, mask);
        var formats = ExclusiveCaptureFormats.Candidates(48000, mix).ToArray();

        Assert.All(formats, format =>
        {
            Assert.Equal(48000, format.SampleRate);
            Assert.Equal(channels, format.Channels);
            Assert.NotEqual(SampleConverter.SampleKind.Unsupported, SampleConverter.GetKind(format));
        });
        Assert.Equal(SampleConverter.SampleKind.Float32, SampleConverter.GetKind(formats[0]));
        foreach (var bits in new[] { 16, 24, 32 })
        {
            Assert.Contains(formats, format => format.Encoding == WaveFormatEncoding.Pcm && format.BitsPerSample == bits);
            Assert.Contains(formats.OfType<WaveFormatExtensible>(), format =>
                format.ChannelMask == mask && format.BitsPerSample == bits &&
                SampleConverter.GetKind(format) != SampleConverter.SampleKind.Float32);
        }
        Assert.Contains(formats.OfType<WaveFormatExtensible>(), format =>
            format.BitsPerSample == 32 && format.ValidBitsPerSample == 24 &&
            SampleConverter.GetKind(format) == SampleConverter.SampleKind.Pcm32);
    }

    [Fact]
    public void 同じレートのミックス形式は有効ビット数とマスクを保つ()
    {
        var mix = new WaveFormatExtensible(48000, 32, 2, false, 20, 0);
        Assert.Contains(mix, ExclusiveCaptureFormats.Candidates(48000, mix));
    }

    [Fact]
    public void 開始時にfloatが拒否されたら破棄してPCMを開始する()
    {
        var created = new List<FakeRecorder>();
        WaveFormat[] formats = [WaveFormat.CreateIeeeFloatWaveFormat(48000, 2), new(48000, 16, 2)];
        using var result = ExclusiveCaptureFormats.Start(formats, format =>
        {
            var recorder = new FakeRecorder(format);
            created.Add(recorder);
            return recorder;
        }, recorder =>
        {
            if (recorder.Format.Encoding == WaveFormatEncoding.IeeeFloat)
                throw new AudioFormatNotSupportedException(unchecked((int)0x88890008));
        });

        Assert.Equal(2, created.Count);
        Assert.True(created[0].Disposed);
        Assert.Same(created[1], result);
        Assert.False(result.Disposed);
        Assert.Equal(WaveFormatEncoding.Pcm, result.Format.Encoding);
    }

    [Theory]
    [InlineData(unchecked((int)0x8889000A))]
    [InlineData(unchecked((int)0x88890004))]
    [InlineData(unchecked((int)0x8889000E))]
    public void 使用中や切断や排他禁止は再試行せず破棄する(int errorCode)
    {
        var created = new List<FakeRecorder>();
        var failure = new CoreAudioException(errorCode);
        var actual = Assert.Throws<CoreAudioException>(() => ExclusiveCaptureFormats.Start(
            ExclusiveCaptureFormats.Candidates(48000, new WaveFormat(48000, 16, 2)), format =>
            {
                var recorder = new FakeRecorder(format);
                created.Add(recorder);
                return recorder;
            }, _ => throw failure));

        Assert.Same(failure, actual);
        Assert.True(Assert.Single(created).Disposed);
    }

    [Fact]
    public void 全候補が拒否されたら全て破棄して原因を保持する()
    {
        var created = new List<FakeRecorder>();
        var failure = new AudioFormatNotSupportedException(unchecked((int)0x88890008));
        var actual = Assert.Throws<NotSupportedException>(() => ExclusiveCaptureFormats.Start(
            ExclusiveCaptureFormats.Candidates(48000, new WaveFormat(48000, 16, 2)), format =>
            {
                var recorder = new FakeRecorder(format);
                created.Add(recorder);
                return recorder;
            }, _ => throw failure));

        Assert.Same(failure, actual.InnerException);
        Assert.NotEmpty(created);
        Assert.All(created, recorder => Assert.True(recorder.Disposed));
    }

    [Fact]
    public void 候補がなければレコーダーを作らず失敗する()
    {
        Assert.Throws<NotSupportedException>(() => ExclusiveCaptureFormats.Start<FakeRecorder>([],
            _ => throw new InvalidOperationException(), _ => throw new InvalidOperationException()));
    }

    [Theory]
    [InlineData(AudioApi.WasapiExclusive, 20)]
    [InlineData(AudioApi.WasapiExclusive, 3)]
    [InlineData(AudioApi.WasapiShared, 20)]
    [InlineData(AudioApi.WasapiLoopback, 20)]
    [Trait("Category", "Hardware")]
    public void 実機の入力を開始して解放後に再度開始できる(AudioApi api, int latencyMilliseconds)
    {
        Assert.SkipUnless(Environment.GetEnvironmentVariable("TUMIKI_TEST_WASAPI_CAPTURE") == "1", "実機確認時のみ実行します");
        using var enumerator = new MMDeviceEnumerator();
        var flow = api == AudioApi.WasapiLoopback ? DataFlow.Render : DataFlow.Capture;
        Assert.SkipUnless(enumerator.HasDefaultAudioEndpoint(flow, Role.Console), "既定のデバイスがありません");
        using var device = enumerator.GetDefaultAudioEndpoint(flow, Role.Console);
        using var client = device.CreateAudioClient();
        var ctx = new DeviceOpenContext(client.MixFormat.SampleRate, 480, latencyMilliseconds);
        var deviceRef = new AudioDeviceRef(api, device.ID, device.FriendlyName);
        for (var attempt = 0; attempt < 2; attempt++)
        {
            using var input = new WasapiInputDevice(deviceRef, ctx);
            input.Start();
            Assert.NotNull(input.InputFormat);
            Assert.Equal(ctx.SampleRate, input.InputFormat.SampleRate);
            Assert.Contains("bit", input.InputFormat.SampleFormat);
            Assert.Null(input.OutputFormat);
            if (api != AudioApi.WasapiLoopback)
                Assert.True(SpinWait.SpinUntil(() => input.Input!.Ring.AvailableFrames > 0 || input.Error != null, 3000));
            Assert.Null(input.Error);
        }
    }

    sealed class FakeRecorder(WaveFormat format) : IDisposable
    {
        public WaveFormat Format { get; } = format;
        public bool Disposed { get; private set; }
        public void Dispose() => Disposed = true;
    }
}
