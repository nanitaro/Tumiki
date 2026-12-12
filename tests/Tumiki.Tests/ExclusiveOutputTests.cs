// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using NAudio.CoreAudioApi;
using Tumiki.Audio.Devices;
using Tumiki.Audio.Engine;
using Tumiki.Audio.Session;
using Tumiki.Core.Devices;

namespace Tumiki.Tests;

[Collection("Plugins")]
public sealed class ExclusiveOutputTests
{
    [Theory]
    [InlineData(AudioApi.WasapiExclusive, 96000, 48000, 48000, true)]
    [InlineData(AudioApi.WasapiExclusive, 44100, 48000, 48000, true)]
    [InlineData(AudioApi.WasapiExclusive, 48000, 48000, 48000, false)]
    [InlineData(AudioApi.WasapiShared, 96000, 48000, 96000, false)]
    public void マスターの確定レートを反映して後続デバイスを開く(AudioApi api, int requestedRate, int actualRate, int engineRate, bool warns)
    {
        var masterRef = new AudioDeviceRef(api, "master", "テストマスター");
        var secondaryRef = new AudioDeviceRef(AudioApi.WasapiShared, "secondary", "追加出力");
        var settings = new AudioSettings { MasterDevice = masterRef, SampleRate = requestedRate, BitDepth = AudioBitDepth.Pcm24, Dither = AudioDitherMode.None, BlockSize = 256, LatencyMilliseconds = 20 };
        var requirements = new DeviceRequirements();
        requirements.AudioOutputs.Add(masterRef);
        requirements.AudioOutputs.Add(secondaryRef);
        var opened = new List<(AudioDeviceRef Device, DeviceOpenContext Context)>();
        var engine = new AudioEngine();
        using var devices = DeviceSet.Open(settings, masterRef, requirements, engine, (device, context, ensureAvailable) =>
        {
            opened.Add((device, context));
            return new FakeOutput(device, context, device == masterRef ? actualRate : context.SampleRate, ensureAvailable);
        });

        Assert.Equal(engineRate, devices.SampleRate);
        Assert.Equal(256, devices.BlockSize);
        Assert.Equal("24bit PCM", devices.MasterSampleFormat);
        Assert.Equal(new DeviceAudioFormat(actualRate, "24bit PCM"), devices.GetAudioFormat(masterRef, isOutput: true));
        Assert.Equal(new DeviceAudioFormat(engineRate, "24bit PCM"), devices.GetAudioFormat(secondaryRef, isOutput: true));
        Assert.Equal(devices.GetAudioFormat(masterRef, isOutput: true), devices.GetAudioFormat(null, isOutput: true));
        Assert.Null(devices.GetAudioFormat(masterRef, isOutput: false));
        Assert.Null(devices.GetAudioFormat(null, isOutput: false));
        Assert.Null(devices.GetAudioFormat(masterRef with { Id = "missing" }, isOutput: true));
        Assert.Equal(requestedRate, settings.SampleRate);
        Assert.Equal(2, opened.Count);
        Assert.Equal(requestedRate, opened[0].Context.SampleRate);
        Assert.Equal(AudioBitDepth.Pcm24, opened[0].Context.BitDepth);
        Assert.Equal(AudioBitDepth.Pcm24, opened[1].Context.BitDepth);
        Assert.Equal(AudioDitherMode.None, opened[0].Context.Dither);
        Assert.Equal(AudioDitherMode.None, opened[1].Context.Dither);
        Assert.Equal(engineRate, opened[1].Context.SampleRate);
        Assert.Equal(engineRate * 20 / 1000, opened[1].Context.LatencyFrames);
        Assert.Equal(Math.Max(256 * 8, engineRate / 2), devices.GetOutputBus(secondaryRef)!.Ring.CapacityFrames);
        Assert.Equal(warns, devices.Warning != null);
        if (warns)
        {
            Assert.Contains($"{requestedRate} Hz → {actualRate} Hz", devices.Warning!);
        }
        Assert.Empty(devices.Statuses);
        engine.SetHook(devices);
        devices.Start();
        Assert.Equal(1, engine.BlockCounter);
        Assert.Equal(256, devices.GetOutputBus(masterRef)!.Ring.AvailableFrames);
    }

    [Fact]
    [Trait("Category", "Hardware")]
    public void 実機で排他マスターの代替レートに追従し停止後に警告を消す()
    {
        Assert.SkipUnless(Environment.GetEnvironmentVariable("TUMIKI_TEST_WASAPI_OUTPUT") == "1", "実機確認時のみ実行します");
        using var enumerator = new MMDeviceEnumerator();
        Assert.SkipUnless(enumerator.HasDefaultAudioEndpoint(DataFlow.Render, Role.Console), "既定の出力デバイスがありません");
        using var device = enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Console);
        var master = new AudioDeviceRef(AudioApi.WasapiExclusive, device.ID, device.FriendlyName);
        using var session = new GraphSession();
        session.ApplySettings(new AudioSettings { MasterDevice = master, SampleRate = 12345 });

        Assert.True(session.Start(), session.LastError);
        Assert.NotEqual(12345, session.Format.SampleRate);
        Assert.Equal(session.Format, session.Engine.Plan!.Format);
        Assert.False(string.IsNullOrEmpty(session.MasterSampleFormat));
        Assert.Equal(new DeviceAudioFormat(session.Format.SampleRate, session.MasterSampleFormat!), session.GetDeviceAudioFormat(master, isOutput: true));
        Assert.Equal(12345, session.Settings.SampleRate);
        Assert.Contains($"12345 Hz → {session.Format.SampleRate} Hz", session.AudioWarning!);
        Assert.True(SpinWait.SpinUntil(() => session.Engine.BlockCounter > 0, 3000));
        Assert.Empty(session.DeviceStatuses);
        var actualRate = session.Format.SampleRate;
        session.Stop();
        Assert.Null(session.AudioWarning);
        Assert.Null(session.MasterSampleFormat);
        Assert.Null(session.GetDeviceAudioFormat(master, isOutput: true));

        session.ApplySettings(session.Settings with { SampleRate = actualRate });
        Assert.True(session.Start(), session.LastError);
        Assert.Equal(actualRate, session.Format.SampleRate);
        Assert.Null(session.AudioWarning);
    }

    sealed class FakeOutput : OpenAudioDevice
    {
        readonly Action<int>? _ensureAvailable;
        readonly int _blockSize;

        public FakeOutput(AudioDeviceRef device, DeviceOpenContext context, int sampleRate, Action<int>? ensureAvailable) : base(device)
        {
            OutputSampleRate = sampleRate;
            _ensureAvailable = ensureAvailable;
            _blockSize = context.BlockSize;
            Output = new OutputBus(2, context.BlockSize, Math.Max(context.BlockSize * 8, sampleRate / 2));
        }

        public override int? OutputSampleRate { get; }
        public override string? OutputSampleFormat => "24bit PCM";
        public override void Start() => _ensureAvailable?.Invoke(_blockSize);
        public override void Dispose() { }
    }
}
