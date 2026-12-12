// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using NAudio.CoreAudioApi;
using NAudio.Wave;
using Tumiki.Audio.Diagnostics;
using Tumiki.Core.Devices;

namespace Tumiki.Audio.Devices;

/// <summary>WASAPI の入力 (共有・排他・ループバック)。</summary>
internal sealed class WasapiInputDevice : OpenAudioDevice
{
    WasapiRecorder? _recorder;
    readonly Func<WasapiRecorder>? _startExclusive;
    readonly int _sampleRate;

    public override DeviceAudioFormat? InputFormat => _recorder is { } recorder
        ? DeviceAudioFormat.FromWaveFormat(recorder.WaveFormat) : null;

    public WasapiInputDevice(AudioDeviceRef deviceRef, DeviceOpenContext ctx) : base(deviceRef)
    {
        var loopback = deviceRef.Api == AudioApi.WasapiLoopback;
        var device = WasapiDevices.Find(deviceRef, loopback ? DataFlow.Render : DataFlow.Capture);
        _sampleRate = ctx.SampleRate;

        WasapiRecorder Build(WaveFormat? requestedFormat)
        {
            var builder = new WasapiRecorderBuilder().WithDevice(device).WithBufferLength(ctx.LatencyMilliseconds);
            builder = deviceRef.Api switch
            {
                AudioApi.WasapiExclusive => builder.WithExclusiveMode().WithEventSync(),
                AudioApi.WasapiLoopback => builder.WithLoopbackCapture(),
                _ => builder.WithSharedMode().WithEventSync(),
            };
            if (requestedFormat != null) builder = builder.WithFormat(requestedFormat);
            return builder.Build();
        }

        WaveFormat format;
        if (deviceRef.Api == AudioApi.WasapiExclusive)
        {
            using var client = device.CreateAudioClient();
            var formats = ExclusiveCaptureFormats.Candidates(ctx.SampleRate, client.MixFormat, ctx.BitDepth)
                .Where(candidate => client.IsFormatSupported(AudioClientShareMode.Exclusive, candidate)).ToArray();
            if (formats.Length == 0)
                throw new NotSupportedException($"WASAPI 排他入力で対応するサンプル形式がありません: {deviceRef.Name} ({ctx.SampleRate} Hz / {client.MixFormat.Channels} チャンネル)");
            format = formats[0];
            _startExclusive = () => ExclusiveCaptureFormats.Start(formats, candidate =>
            {
                var recorder = Build(candidate);
                Attach(recorder);
                return recorder;
            }, recorder => recorder.StartRecording());
        }
        else
        {
            var channels = WasapiDevices.MixChannels(device);
            try { _recorder = Build(AudioSampleFormats.Create(ctx.SampleRate, channels, ctx.BitDepth)); }
            catch when (ctx.BitDepth == AudioBitDepth.Auto) { _recorder = Build(null); }
            format = _recorder.WaveFormat;
        }
        if (format.SampleRate != ctx.SampleRate)
        {
            _recorder?.Dispose();
            throw new InvalidOperationException($"入力デバイスのサンプルレート ({format.SampleRate} Hz) がエンジン ({ctx.SampleRate} Hz) と違います: {deviceRef.Name}");
        }
        if (SampleConverter.GetKind(format) == SampleConverter.SampleKind.Unsupported)
        {
            _recorder?.Dispose();
            throw new NotSupportedException($"対応していないサンプル形式です: {format}");
        }

        Input = new InputBus(format.Channels, ctx.BlockSize, ctx.RingFrames) { MaxLatencyFrames = ctx.MaxLatencyFrames };
        if (_recorder != null) Attach(_recorder);
    }

    void Attach(WasapiRecorder recorder)
    {
        var format = recorder.WaveFormat;
        var kind = SampleConverter.GetKind(format);
        var scratch = new float[format.SampleRate * format.Channels];
        recorder.DataAvailable += (buffer, flags, _, _) =>
        {
            if ((flags & AudioClientBufferFlags.DataDiscontinuity) != 0)
                DriverDiagnostics?.Record(AudioDiagnosticKind.Discontinuity);
            var count = SampleConverter.ToFloat(buffer, kind, scratch);
            Input!.Ring.Write(scratch.AsSpan(0, count - count % format.Channels));
        };
        recorder.RecordingStopped += OnStopped;
    }

    public override void Start()
    {
        try
        {
            if (_startExclusive != null && _recorder == null) _recorder = _startExclusive();
            else _recorder!.StartRecording();
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException($"入力デバイスを開始できませんでした: {Ref.Name} ({Ref.Api} / {_sampleRate} Hz): {ex.Message}", ex);
        }
    }

    public override void Dispose()
    {
        try { _recorder?.StopRecording(); } catch { }
        _recorder?.Dispose();
    }
}
