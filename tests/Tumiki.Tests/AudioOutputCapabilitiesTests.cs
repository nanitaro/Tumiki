// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using NAudio.CoreAudioApi;
using Tumiki.Audio.Devices;
using Tumiki.Audio.Session;
using Tumiki.Core.Devices;

namespace Tumiki.Tests;

[Collection("Plugins")]
public sealed class AudioOutputCapabilitiesTests
{
    [Fact]
    public void 対応するFsとそのFsのビット深度だけを表示し自動は常に残す()
    {
        var capabilities = AudioOutputCapabilities.Probe([44100, 48000, 96000, 192000], 48000,
            (rate, depth) => rate == 48000 && depth == AudioBitDepth.Pcm24 || rate == 96000 && depth == AudioBitDepth.Float32);

        Assert.Equal(new[] { 48000, 96000 }, capabilities.SampleRates);
        Assert.Equal(new[] { AudioBitDepth.Auto, AudioBitDepth.Pcm24 }, capabilities.GetBitDepths(48000));
        Assert.Equal(new[] { AudioBitDepth.Auto, AudioBitDepth.Float32 }, capabilities.GetBitDepths(96000));
        Assert.Equal(new[] { AudioBitDepth.Auto }, capabilities.GetBitDepths(44100));
        Assert.Null(capabilities.Error);
    }

    [Fact]
    public void 標準リストにないデバイスの現在Fsも候補に含める()
    {
        var capabilities = AudioOutputCapabilities.Probe([44100, 48000, 48000, 0], 32000,
            (rate, depth) => rate == 32000 && depth == AudioBitDepth.Pcm16);
        Assert.Equal(new[] { 32000 }, capabilities.SampleRates);
        Assert.Equal(32000, capabilities.PreferredSampleRate);
        Assert.Equal(new[] { AudioBitDepth.Auto, AudioBitDepth.Pcm16 }, capabilities.GetBitDepths(32000));
    }

    [Fact]
    public void 対応形式なしと照会失敗は候補を捏造しない()
    {
        var unsupported = AudioOutputCapabilities.Probe([44100, 48000], 48000, (_, _) => false);
        Assert.Empty(unsupported.Formats);
        Assert.NotNull(unsupported.Error);
        Assert.Equal(new[] { AudioBitDepth.Auto }, unsupported.GetBitDepths(48000));
        var failure = AudioOutputCapabilities.Query(new AudioDeviceRef(AudioApi.WasapiProcessLoopback, "unused", "unused"), [48000]);
        Assert.Empty(failure.Formats);
        Assert.NotNull(failure.Error);
    }

    [Theory]
    [InlineData(AudioApi.WasapiExclusive)]
    [InlineData(AudioApi.WasapiShared)]
    [InlineData(AudioApi.WinMM)]
    [InlineData(AudioApi.DirectSound)]
    [Trait("Category", "Hardware")]
    public void 実機の対応形式を再生せずに取得できる(AudioApi api)
    {
        Assert.SkipUnless(Environment.GetEnvironmentVariable("TUMIKI_TEST_WASAPI_OUTPUT") == "1", "実機確認時のみ実行します");
        var outputs = AudioDeviceCatalog.GetOutputs(api);
        Assert.SkipUnless(outputs.Count > 0, "出力デバイスがありません");
        var capabilities = AudioOutputCapabilities.Query(outputs[0].Ref, [44100, 48000, 96000]);
        Assert.Null(capabilities.Error);
        Assert.NotEmpty(capabilities.SampleRates);
        foreach (var rate in capabilities.SampleRates)
        {
            Assert.Equal(AudioBitDepth.Auto, capabilities.GetBitDepths(rate)[0]);
            Assert.True(capabilities.GetBitDepths(rate).Count > 1);
        }
        if (api == AudioApi.WasapiShared)
            Assert.Contains(new AudioFormatChoice(96000, AudioBitDepth.Pcm24), capabilities.Formats);
    }

    [Fact]
    [Trait("Category", "Hardware")]
    public void 動作中の排他マスターも対応形式を取得できエンジンは継続する()
    {
        Assert.SkipUnless(Environment.GetEnvironmentVariable("TUMIKI_TEST_WASAPI_OUTPUT") == "1", "実機確認時のみ実行します");
        using var enumerator = new MMDeviceEnumerator();
        Assert.SkipUnless(enumerator.HasDefaultAudioEndpoint(DataFlow.Render, Role.Console), "既定の出力がありません");
        using var device = enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Console);
        var master = new AudioDeviceRef(AudioApi.WasapiExclusive, device.ID, device.FriendlyName);
        using var session = new GraphSession();
        session.ApplySettings(new AudioSettings { MasterDevice = master });
        Assert.True(session.Start(), session.LastError);
        var capabilities = session.GetOutputCapabilities(master, [44100, 48000, 96000]);
        Assert.Null(capabilities.Error);
        Assert.Contains(session.Format.SampleRate, capabilities.SampleRates);
        var block = session.Engine.BlockCounter;
        Assert.True(SpinWait.SpinUntil(() => session.Engine.BlockCounter > block, 3000));
        Assert.Empty(session.DeviceStatuses);
    }
}
