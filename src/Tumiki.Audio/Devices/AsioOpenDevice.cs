// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using NAudio.Wave;
using Tumiki.Audio.Diagnostics;
using Tumiki.Core.Devices;

namespace Tumiki.Audio.Devices;

/// <summary>
/// ASIO ドライバ (同時に開けるのは 1 つ)。入力と出力の両方を 1 つのコールバックで扱う。
/// マスターの場合は、コールバックの中でエンジンを回す。
/// </summary>
internal sealed class AsioOpenDevice : OpenAudioDevice
{
    const int MaxChannels = 32;

    readonly AsioDevice _device;
    readonly PcmOutputConverter? _outputConverter;
    readonly float[] _scratch;
    Action<int>? _ensureAvailable;
    int _maxLatencyFrames;

    public AsioOpenDevice(AudioDeviceRef deviceRef, DeviceOpenContext ctx, bool needInput, bool needOutput) : base(deviceRef)
    {
        _device = AsioDevice.Open(deviceRef.Id);
        try
        {
            var caps = _device.Capabilities;
            var inputs = needInput ? Enumerable.Range(0, Math.Min(caps.NbInputChannels, MaxChannels)).ToArray() : [];
            var outputs = needOutput ? Enumerable.Range(0, Math.Min(caps.NbOutputChannels, MaxChannels)).ToArray() : [];
            if (inputs.Any(channel => !AudioSampleFormats.Matches(caps.InputChannelInfos[channel].type, ctx.BitDepth)) ||
                outputs.Any(channel => !AudioSampleFormats.Matches(caps.OutputChannelInfos[channel].type, ctx.BitDepth)))
                throw new NotSupportedException("指定したビット深度がASIOドライバの形式と一致しません。ビット深度を自動にするか、ドライバの形式に合わせてください");

            if (outputs.Length > 0)
            {
                _device.InitDuplex(new AsioDuplexOptions
                {
                    InputChannels = inputs,
                    OutputChannels = outputs,
                    SampleRate = ctx.SampleRate,
                    BufferSize = ctx.BlockSize,
                    Processor = Process,
                });
            }
            else
            {
                _device.InitRecording(new AsioRecordingOptions { InputChannels = inputs, SampleRate = ctx.SampleRate, BufferSize = ctx.BlockSize });
                _device.AudioCaptured += OnCaptured;
            }

            FramesPerBuffer = _device.FramesPerBuffer;
            var blockSize = Math.Max(ctx.BlockSize, FramesPerBuffer);
            var ringFrames = Math.Max(ctx.RingFrames, FramesPerBuffer * 8);
            if (inputs.Length > 0) Input = new InputBus(inputs.Length, blockSize, ringFrames) { MaxLatencyFrames = FramesPerBuffer * 2 + blockSize * 2 };
            if (outputs.Length > 0)
            {
                Output = new OutputBus(outputs.Length, blockSize, ringFrames);
                OutputSampleFormat = SampleConverter.DescribeFormat(caps.OutputChannelInfos[outputs[0]].type);
                OutputBitDepth = AudioSampleFormats.BitDepthOf(AudioSampleFormats.FromAsio(_device.CurrentSampleRate, outputs.Length, caps.OutputChannelInfos[outputs[0]].type));
                _outputConverter = new PcmOutputConverter(AudioSampleFormats.FromAsio(_device.CurrentSampleRate, outputs.Length,
                    caps.OutputChannelInfos[outputs[0]].type), ctx.Dither, muteOnSilence: ctx.MuteDitherOnSilence);
            }
            _scratch = new float[Math.Max(inputs.Length, outputs.Length) * FramesPerBuffer];
            _device.Stopped += OnStopped;
            _device.ResyncOccurred += (_, _) => DriverDiagnostics?.Record(AudioDiagnosticKind.Resync);
        }
        catch
        {
            _device.Dispose();
            throw;
        }
    }

    /// <summary>ドライバが決めたバッファの長さ。ASIO がマスターなら、これをエンジンのブロックの長さにする。</summary>
    public int FramesPerBuffer { get; }

    public override int? OutputBufferFrames => Output != null ? FramesPerBuffer * 2 : null;

    public override string? OutputSampleFormat { get; }

    public override int? OutputSampleRate => Output != null ? SampleRate : null;
    public override AudioBitDepth? OutputBitDepth { get; }

    public override string? OutputDither => _outputConverter?.DitherDescription;

    public override DeviceAudioFormat? InputFormat => Input != null
        ? new DeviceAudioFormat(SampleRate, SampleConverter.DescribeFormat(_device.Capabilities.InputChannelInfos[0].type)) : null;

    public int SampleRate => _device.CurrentSampleRate;

    public AudioOutputCapabilities GetOutputCapabilities(IEnumerable<int> sampleRates) => AudioOutputCapabilities.QueryAsio(_device, sampleRates);

    /// <summary>出力をどう用意するかを決める。マスターならエンジンを回す関数、そうでなければ遅延の上限を渡す。</summary>
    public void ConfigureOutput(Action<int>? ensureAvailable, int maxLatencyFrames)
    {
        _ensureAvailable = ensureAvailable;
        _maxLatencyFrames = maxLatencyFrames;
    }

    void Process(in AsioProcessBuffers buffers)
    {
        var frames = buffers.Frames;
        if (Input != null)
        {
            var captured = InputScratch(frames);
            for (int c = 0; c < Math.Min(Input.Channels, buffers.InputChannelCount); c++) Interleave(buffers.GetInput(c), captured, c, Input.Channels);
            Input.Ring.Write(captured);
        }

        if (Output == null) return;
        if (_ensureAvailable != null) _ensureAvailable(frames);
        else if (_maxLatencyFrames > 0) Output.Ring.TrimTo(_maxLatencyFrames + frames);

        var channels = Output.Channels;
        var interleaved = _scratch.AsSpan(0, frames * channels);
        var readFrames = Output.Ring.Read(interleaved);
        for (int channel = 0; channel < buffers.OutputChannelCount; channel++)
        {
            var raw = buffers.RawOutput(channel);
            if (channel >= channels)
            {
                raw.Bytes.Clear();
                continue;
            }
            _outputConverter!.ConvertChannel(interleaved.Slice(0, readFrames * channels), channel, raw.Bytes);
            raw.Bytes.Slice(readFrames * _outputConverter.BytesPerSample).Clear();
        }
        Output.DeviceReadCompleted?.Invoke();
    }

    void OnCaptured(object? sender, AsioAudioCapturedEventArgs e)
    {
        if (Input == null) return;
        var interleaved = InputScratch(e.Frames);
        for (int c = 0; c < Math.Min(Input.Channels, e.ChannelCount); c++) Interleave(e.GetChannel(c), interleaved, c, Input.Channels);
        Input.Ring.Write(interleaved);
    }

    Span<float> InputScratch(int frames)
    {
        var span = _scratch.AsSpan(0, frames * Input!.Channels);
        span.Clear();
        return span;
    }

    static void Interleave(ReadOnlySpan<float> source, Span<float> interleaved, int channel, int channels)
    {
        var frames = Math.Min(source.Length, interleaved.Length / channels);
        for (int f = 0; f < frames; f++) interleaved[f * channels + channel] = source[f];
    }

    public override void Start() => _device.Start();

    public override void Dispose()
    {
        try { _device.Stop(); } catch { }
        _device.Dispose();
    }
}
