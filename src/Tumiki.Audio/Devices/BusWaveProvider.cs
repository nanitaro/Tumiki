// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using NAudio.Wave;
using Tumiki.Core.Devices;
using Tumiki.Audio.Diagnostics;

namespace Tumiki.Audio.Devices;

/// <summary>
/// 出力デバイス (WinMM / DirectSound / WASAPI / ASIO 再生) が読みに来る IWaveProvider。
/// マスターデバイスの場合は、足りない分だけエンジンを回してから読む。
/// </summary>
internal sealed class BusWaveProvider : IWaveProvider
{
    readonly OutputBus _bus;
    readonly PcmOutputConverter _converter;
    readonly int _bytesPerFrame;
    readonly float[] _scratch;
    readonly Action<int>? _ensureAvailable;

    public BusWaveProvider(OutputBus bus, WaveFormat format, Action<int>? ensureAvailable, int maxLatencyFrames, AudioDitherMode dither = AudioDitherMode.Auto,
        bool muteDitherOnSilence = false)
    {
        _bus = bus;
        WaveFormat = format;
        _converter = new PcmOutputConverter(format, dither, muteOnSilence: muteDitherOnSilence);
        if (bus.Channels != format.Channels) throw new ArgumentException("出力バスのチャンネル数が一致しません", nameof(bus));
        _bytesPerFrame = _converter.BytesPerSample * format.Channels;
        _ensureAvailable = ensureAvailable;
        MaxLatencyFrames = maxLatencyFrames;
        _scratch = new float[bus.Channels * 4096];
    }

    public WaveFormat WaveFormat { get; }

    public string DitherDescription => _converter.DitherDescription;

    /// <summary>マスター以外の出力で、遅延がこれ以上たまったら古いデータを捨てる (ドリフト対策)。</summary>
    public int MaxLatencyFrames { get; }

    public int Read(Span<byte> buffer)
    {
        var totalFrames = buffer.Length / _bytesPerFrame;
        var chunkFrames = _scratch.Length / _bus.Channels;
        var missingFrames = 0;
        var availableAtShortage = -1;
        if (_ensureAvailable == null && MaxLatencyFrames > 0) _bus.Ring.TrimTo(MaxLatencyFrames + totalFrames);

        for (int done = 0; done < totalFrames;)
        {
            var frames = Math.Min(chunkFrames, totalFrames - done);
            _ensureAvailable?.Invoke(frames);
            var samples = _scratch.AsSpan(0, frames * _bus.Channels);
            var readFrames = _bus.Ring.Read(samples, reportUnderflow: false);
            if (readFrames < frames)
            {
                missingFrames += frames - readFrames;
                if (availableAtShortage < 0) availableAtShortage = readFrames;
            }
            var output = buffer.Slice(done * _bytesPerFrame, frames * _bytesPerFrame);
            _converter.ConvertInterleaved(samples.Slice(0, readFrames * _bus.Channels), output);
            output.Slice(readFrames * _bytesPerFrame).Clear();
            done += frames;
        }
        // 端数のバイトは無音にする
        buffer.Slice(totalFrames * _bytesPerFrame).Clear();
        if (missingFrames > 0) _bus.Ring.Diagnostics?.Record(AudioDiagnosticKind.Underflow, missingFrames,
            availableAtShortage, _bus.Ring.CapacityFrames);
        // 1 回の読み込みで ensureAvailable を何度か呼ぶことがあるので、知らせるのは読み込みを終えたここ
        _bus.DeviceReadCompleted?.Invoke();
        return buffer.Length;
    }
}
