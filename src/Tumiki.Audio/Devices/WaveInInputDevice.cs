// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using NAudio.Wave;
using Tumiki.Core.Devices;

namespace Tumiki.Audio.Devices;

/// <summary>WinMM の入力。</summary>
internal sealed class WaveInInputDevice : OpenAudioDevice
{
    readonly WaveIn _waveIn;
    readonly float[] _scratch;
    readonly SampleConverter.SampleKind _kind;

    public override DeviceAudioFormat? InputFormat => DeviceAudioFormat.FromWaveFormat(_waveIn.WaveFormat);

    public WaveInInputDevice(AudioDeviceRef deviceRef, DeviceOpenContext ctx) : base(deviceRef)
    {
        var index = -1;
        for (int i = 0; i < WaveIn.DeviceCount; i++)
        {
            var name = WaveIn.GetCapabilities(i).ProductName;
            if (name == deviceRef.Id || name == deviceRef.Name) { index = i; break; }
        }
        if (index < 0) throw new InvalidOperationException($"WinMM の入力デバイスが見つかりません: {deviceRef.Name}");

        var channels = Math.Max(1, WaveIn.GetCapabilities(index).Channels);
        _waveIn = new WaveIn
        {
            DeviceNumber = index,
            WaveFormat = AudioSampleFormats.Create(ctx.SampleRate, channels, ctx.BitDepth == AudioBitDepth.Auto ? AudioBitDepth.Pcm16 : ctx.BitDepth),
            BufferMilliseconds = Math.Max(25, ctx.LatencyMilliseconds),
            NumberOfBuffers = 3,
        };
        _kind = SampleConverter.GetKind(_waveIn.WaveFormat);
        _scratch = new float[ctx.SampleRate * channels];
        Input = new InputBus(channels, ctx.BlockSize, ctx.RingFrames) { MaxLatencyFrames = ctx.MaxLatencyFrames };
        _waveIn.DataAvailable += (_, e) =>
        {
            var n = SampleConverter.ToFloat(e.BufferSpan.Slice(0, e.BytesRecorded), _kind, _scratch);
            Input.Ring.Write(_scratch.AsSpan(0, n - n % channels));
        };
        _waveIn.RecordingStopped += OnStopped;
    }

    public override void Start() => _waveIn.StartRecording();

    public override void Dispose()
    {
        try { _waveIn.StopRecording(); } catch { }
        _waveIn.Dispose();
    }
}
