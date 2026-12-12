// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using NAudio.CoreAudioApi;
using NAudio.Wave;
using Tumiki.Core.Devices;

namespace Tumiki.Audio.Devices;

/// <summary>WinMM / DirectSound / WASAPI の出力。デバイスが IWaveProvider を読みに来る方式。</summary>
internal sealed class PlayerOutputDevice : OpenAudioDevice
{
    readonly IWavePlayer _player;

    public override int? OutputSampleRate { get; }
    public override int? OutputBufferFrames { get; }

    public override string? OutputSampleFormat { get; }
    public override AudioBitDepth? OutputBitDepth { get; }

    public override string? OutputDither { get; }

    public PlayerOutputDevice(AudioDeviceRef deviceRef, DeviceOpenContext ctx, Action<int>? ensureAvailable) : base(deviceRef)
    {
        int channels;
        WaveFormat? deviceMixFormat = null;
        Func<WaveFormat, IWavePlayer> create;
        switch (deviceRef.Api)
        {
            case AudioApi.WinMM:
            {
                var index = FindWaveOut(deviceRef);
                channels = Math.Max(1, WaveOut.GetCapabilities(index).Channels);
                // WinMM はバッファが小さいと途切れて再生が遅れるので、最低 25 ms × 3 にする
                create = _ => new WaveOut { DeviceNumber = index, BufferMilliseconds = Math.Max(25, ctx.LatencyMilliseconds), NumberOfBuffers = 3 };
                break;
            }
            case AudioApi.DirectSound:
                channels = 2;
                create = _ => new DirectSoundOut(Guid.Parse(deviceRef.Id), Math.Max(10, ctx.LatencyMilliseconds));
                break;
            case AudioApi.WasapiShared:
            case AudioApi.WasapiExclusive:
            {
                var device = WasapiDevices.Find(deviceRef, DataFlow.Render);
                channels = WasapiDevices.MixChannels(device);
                using var client = device.CreateAudioClient();
                deviceMixFormat = client.MixFormat;
                var exclusive = deviceRef.Api == AudioApi.WasapiExclusive;
                create = _ =>
                {
                    var builder = new WasapiPlayerBuilder().WithDevice(device).WithLatency(ctx.LatencyMilliseconds).WithEventSync();
                    return (exclusive ? builder.WithExclusiveMode() : builder.WithSharedMode()).Build();
                };
                break;
            }
            default:
                throw new NotSupportedException($"この API の出力には対応していません: {deviceRef.Api}");
        }

        (_player, var provider) = InitPlayer(create, channels, ctx, ensureAvailable, deviceRef.Api == AudioApi.WasapiExclusive, deviceMixFormat);
        var outputFormat = _player is WasapiPlayer wasapi ? wasapi.OutputWaveFormat : provider.WaveFormat;
        OutputSampleRate = outputFormat.SampleRate;
        OutputBufferFrames = _player switch
        {
            WaveOut wave => outputFormat.ConvertLatencyToByteSize(wave.BufferMilliseconds) / outputFormat.BlockAlign * wave.NumberOfBuffers,
            DirectSoundOut => Math.Max(10, ctx.LatencyMilliseconds) * (outputFormat.AverageBytesPerSecond / 1000) / outputFormat.BlockAlign * 2,
            WasapiPlayer wasapiPlayer => wasapiPlayer.BufferSizeFrames * (deviceRef.Api == AudioApi.WasapiExclusive ? 2 : 1),
            _ => ctx.LatencyFrames,
        };
        OutputSampleFormat = SampleConverter.DescribeFormat(outputFormat);
        OutputBitDepth = AudioSampleFormats.BitDepthOf(outputFormat);
        OutputDither = provider.DitherDescription;
        _player.PlaybackStopped += OnStopped;
        if (_player is WasapiPlayer eventPlayer && deviceRef.Api == AudioApi.WasapiExclusive)
            eventPlayer.EventSyncTimedOut += elapsed => DriverDiagnostics?.RecordNotificationTimeout(elapsed);
        GC.KeepAlive(provider);
    }

    (IWavePlayer, BusWaveProvider) InitPlayer(Func<WaveFormat, IWavePlayer> create, int channels, DeviceOpenContext ctx, Action<int>? ensureAvailable, bool exclusive, WaveFormat? mixFormat)
    {
        var candidates = PlayerOutputFormats.Candidates(ctx, channels, exclusive, mixFormat, ensureAvailable != null);
        Exception? last = null;
        foreach (var format in candidates)
        {
            var player = create(format);
            try
            {
                var actual = exclusive && player is WasapiPlayer wasapi
                    ? PlayerOutputFormats.ResolveExclusive(format, ctx, mixFormat!, ensureAvailable != null,
                        wasapi.IsFormatSupported, wasapi.GetSupportedExclusiveFormat)
                    : format;
                PlayerOutputFormats.ValidateSampleRate(actual, ctx, ensureAvailable != null);
                var actualContext = ctx with { SampleRate = actual.SampleRate };
                Output = new OutputBus(actual.Channels, ctx.BlockSize, actualContext.RingFrames);
                var provider = new BusWaveProvider(Output, actual, ensureAvailable, ensureAvailable == null ? actualContext.MaxLatencyFrames : 0, ctx.Dither, ctx.MuteDitherOnSilence);
                player.Init(provider);
                if (player is WasapiPlayer initialized && !AudioSampleFormats.Matches(initialized.OutputWaveFormat, ctx.BitDepth))
                    throw new NotSupportedException("指定したビット深度で出力デバイスを開けませんでした");
                return (player, provider);
            }
            catch (Exception ex)
            {
                last = ex;
                player.Dispose();
            }
        }
        throw new InvalidOperationException($"出力デバイスを開けませんでした: {Ref.Name} ({last?.Message})", last);
    }

    static int FindWaveOut(AudioDeviceRef r)
    {
        for (int i = 0; i < WaveOut.DeviceCount; i++)
        {
            var name = WaveOut.GetCapabilities(i).ProductName;
            if (name == r.Id || name == r.Name) return i;
        }
        throw new InvalidOperationException($"WinMM の出力デバイスが見つかりません: {r.Name}");
    }

    public override void Start() => _player.Play();

    public override void Dispose()
    {
        try { _player.Stop(); } catch { }
        _player.Dispose();
    }
}
