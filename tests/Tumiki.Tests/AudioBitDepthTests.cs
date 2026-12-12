// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using NAudio.CoreAudioApi;
using NAudio.Wave;
using NAudio.Wave.Asio;
using Tumiki.Audio.Devices;
using Tumiki.Audio.Session;
using Tumiki.Core.Devices;
using Tumiki.Core.Project;

namespace Tumiki.Tests;

[Collection("Plugins")]
public sealed class AudioBitDepthTests
{
    [Theory]
    [InlineData(AudioBitDepth.Auto)]
    [InlineData(AudioBitDepth.Float32)]
    [InlineData(AudioBitDepth.Pcm32)]
    [InlineData(AudioBitDepth.Pcm24)]
    [InlineData(AudioBitDepth.Pcm16)]
    public void ビット深度を保存して読み戻す(AudioBitDepth bitDepth)
    {
        var document = new ProjectDocument { Audio = new AudioSettings { BitDepth = bitDepth } };
        Assert.Equal(bitDepth, ProjectDocument.FromJson(document.ToJson()).Audio.BitDepth);
    }

    [Fact]
    public void 古いプロジェクトのビット深度は自動になる() =>
        Assert.Equal(AudioBitDepth.Auto, ProjectDocument.FromJson("{\"audio\":{\"sampleRate\":48000}}").Audio.BitDepth);

    [Theory]
    [InlineData(AudioBitDepth.Float32, 32, true)]
    [InlineData(AudioBitDepth.Pcm32, 32, false)]
    [InlineData(AudioBitDepth.Pcm24, 24, false)]
    [InlineData(AudioBitDepth.Pcm16, 16, false)]
    public void 指定した形式だけを生成し排他の候補も同じビット深度に限定する(AudioBitDepth bitDepth, int bits, bool isFloat)
    {
        var format = AudioSampleFormats.Create(48000, 2, bitDepth);
        Assert.Equal(bits, format.BitsPerSample);
        Assert.Equal(isFloat ? WaveFormatEncoding.IeeeFloat : WaveFormatEncoding.Pcm, format.Encoding);
        var candidates = ExclusiveCaptureFormats.Candidates(48000, new WaveFormatExtensible(44100, 32, 2), bitDepth).ToArray();
        Assert.NotEmpty(candidates);
        Assert.All(candidates, candidate =>
        {
            Assert.Equal(48000, candidate.SampleRate);
            Assert.Equal(2, candidate.Channels);
            Assert.Equal(bits, candidate is WaveFormatExtensible extensible ? extensible.ValidBitsPerSample : candidate.BitsPerSample);
            Assert.Equal(isFloat, SampleConverter.GetKind(candidate) == SampleConverter.SampleKind.Float32);
        });
    }

    [Fact]
    public void PCM32とfloat32と24bit格納を区別する()
    {
        var floatFormat = WaveFormat.CreateIeeeFloatWaveFormat(48000, 2);
        var pcm32 = new WaveFormat(48000, 32, 2);
        var pcm24In32 = new WaveFormatExtensible(48000, 32, 2, false, 24, 3);
        Assert.False(AudioSampleFormats.Matches(floatFormat, AudioBitDepth.Pcm32));
        Assert.False(AudioSampleFormats.Matches(pcm32, AudioBitDepth.Float32));
        Assert.False(AudioSampleFormats.Matches(pcm24In32, AudioBitDepth.Pcm32));
        Assert.True(AudioSampleFormats.Matches(pcm24In32, AudioBitDepth.Pcm24));
    }

    [Fact]
    public void 明示指定の排他出力はビット深度を保ってマスターだけ別レートも探す()
    {
        var mix = new WaveFormatExtensible(44100, 32, 2);
        var master = AudioSampleFormats.ExclusiveOutputCandidates(96000, mix, AudioBitDepth.Pcm16, allowRateChange: true).ToArray();
        Assert.Equal(new[] { 96000, 44100, 48000 }, master.Select(format => format.SampleRate).Distinct());
        Assert.All(master, format => Assert.Equal(16, format.BitsPerSample));
        var secondary = AudioSampleFormats.ExclusiveOutputCandidates(96000, mix, AudioBitDepth.Pcm16, allowRateChange: false).ToArray();
        Assert.NotEmpty(secondary);
        Assert.All(secondary, format => Assert.Equal(96000, format.SampleRate));
    }

    [Theory]
    [InlineData(AsioSampleType.Int16LSB, AudioBitDepth.Pcm16)]
    [InlineData(AsioSampleType.Int24LSB, AudioBitDepth.Pcm24)]
    [InlineData(AsioSampleType.Int32LSB, AudioBitDepth.Pcm32)]
    [InlineData(AsioSampleType.Float32LSB, AudioBitDepth.Float32)]
    public void ASIOはドライバの形式と一致する指定だけ許可する(AsioSampleType nativeFormat, AudioBitDepth matching)
    {
        Assert.True(AudioSampleFormats.Matches(nativeFormat, AudioBitDepth.Auto));
        foreach (var bitDepth in Enum.GetValues<AudioBitDepth>().Where(value => value != AudioBitDepth.Auto))
            Assert.Equal(bitDepth == matching, AudioSampleFormats.Matches(nativeFormat, bitDepth));
    }

    [Theory]
    [InlineData(AudioBitDepth.Float32, "32bit float")]
    [InlineData(AudioBitDepth.Pcm32, "32bit PCM")]
    [InlineData(AudioBitDepth.Pcm24, "24bit PCM")]
    [InlineData(AudioBitDepth.Pcm16, "16bit PCM")]
    [Trait("Category", "Hardware")]
    public void 実機のWASAPI共有出力にビット深度を適用する(AudioBitDepth bitDepth, string expected)
    {
        Assert.SkipUnless(Environment.GetEnvironmentVariable("TUMIKI_TEST_WASAPI_OUTPUT") == "1", "実機確認時のみ実行します");
        using var enumerator = new MMDeviceEnumerator();
        Assert.SkipUnless(enumerator.HasDefaultAudioEndpoint(DataFlow.Render, Role.Console), "既定の出力デバイスがありません");
        using var device = enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Console);
        using var session = new GraphSession();
        session.ApplySettings(new AudioSettings
        {
            MasterDevice = new AudioDeviceRef(AudioApi.WasapiShared, device.ID, device.FriendlyName),
            BitDepth = bitDepth,
        });
        Assert.True(session.Start(), session.LastError);
        Assert.Equal(expected, session.MasterSampleFormat);
        Assert.True(SpinWait.SpinUntil(() => session.Engine.BlockCounter > 0, 3000));
        Assert.Empty(session.DeviceStatuses);
    }

    [Theory]
    [InlineData(AudioBitDepth.Float32, "32bit float")]
    [InlineData(AudioBitDepth.Pcm32, "32bit PCM")]
    [InlineData(AudioBitDepth.Pcm24, "24bit PCM")]
    [InlineData(AudioBitDepth.Pcm16, "16bit PCM")]
    [Trait("Category", "Hardware")]
    public void 実機のWASAPI共有入力にビット深度を適用する(AudioBitDepth bitDepth, string expected)
    {
        Assert.SkipUnless(Environment.GetEnvironmentVariable("TUMIKI_TEST_WASAPI_CAPTURE") == "1", "実機確認時のみ実行します");
        using var enumerator = new MMDeviceEnumerator();
        Assert.SkipUnless(enumerator.HasDefaultAudioEndpoint(DataFlow.Capture, Role.Console), "既定の入力デバイスがありません");
        using var device = enumerator.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Console);
        using var client = device.CreateAudioClient();
        using var input = new WasapiInputDevice(new AudioDeviceRef(AudioApi.WasapiShared, device.ID, device.FriendlyName),
            new DeviceOpenContext(client.MixFormat.SampleRate, 256, 20, bitDepth));
        input.Start();
        Assert.Equal(expected, input.InputFormat!.SampleFormat);
        Assert.True(SpinWait.SpinUntil(() => input.Input!.Ring.AvailableFrames > 0 || input.Error != null, 3000));
        Assert.Null(input.Error);
    }

    [Fact]
    [Trait("Category", "Hardware")]
    public void 実機の排他出力は指定したビット深度を保ち非対応なら失敗する()
    {
        Assert.SkipUnless(Environment.GetEnvironmentVariable("TUMIKI_TEST_WASAPI_OUTPUT") == "1", "実機確認時のみ実行します");
        using var enumerator = new MMDeviceEnumerator();
        Assert.SkipUnless(enumerator.HasDefaultAudioEndpoint(DataFlow.Render, Role.Console), "既定の出力デバイスがありません");
        using var device = enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Console);
        using var client = device.CreateAudioClient();
        var mix = client.MixFormat;
        foreach (var bitDepth in Enum.GetValues<AudioBitDepth>().Where(value => value != AudioBitDepth.Auto))
        {
            var formats = AudioSampleFormats.ExclusiveOutputCandidates(96000, mix, bitDepth, allowRateChange: true)
                .Where(format => client.IsFormatSupported(AudioClientShareMode.Exclusive, format)).ToArray();
            using var session = new GraphSession();
            session.ApplySettings(new AudioSettings
            {
                MasterDevice = new AudioDeviceRef(AudioApi.WasapiExclusive, device.ID, device.FriendlyName),
                SampleRate = 96000,
                BitDepth = bitDepth,
            });
            if (formats.Length == 0)
            {
                Assert.False(session.Start());
                Assert.NotNull(session.LastError);
            }
            else
            {
                Assert.True(session.Start(), session.LastError);
                Assert.Contains(formats, format => format.SampleRate == session.Format.SampleRate &&
                    SampleConverter.DescribeFormat(format) == session.MasterSampleFormat);
            }
        }
    }
}
