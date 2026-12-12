// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using Tumiki.Audio.Diagnostics;

namespace Tumiki.Audio.Devices;

/// <summary>
/// 書き手 1 つ・読み手 1 つのリングバッファ (ロックなし)。サンプルはチャンネルを交互に並べた形で、フレーム単位で扱う。
/// </summary>
public sealed class AudioRingBuffer
{
    readonly float[] _buffer;
    readonly int _capacityFrames;
    long _writeFrames;
    long _readFrames;

    public AudioRingBuffer(int channels, int capacityFrames)
    {
        Channels = channels;
        _capacityFrames = capacityFrames;
        _buffer = new float[channels * capacityFrames];
    }

    public int Channels { get; }

    public AudioDiagnosticSource? Diagnostics { get; set; }
    public bool ReportUnderflow { get; set; }
    public bool ReportTrimming { get; set; } = true;

    public int CapacityFrames => _capacityFrames;

    /// <summary>読めるフレーム数。</summary>
    public int AvailableFrames => (int)(Volatile.Read(ref _writeFrames) - Volatile.Read(ref _readFrames));

    public int FreeFrames => _capacityFrames - AvailableFrames;

    /// <summary>書き込む (書き手のスレッド)。入りきらない分は捨て、書けたフレーム数を返す。</summary>
    public int Write(ReadOnlySpan<float> interleaved)
    {
        var requested = interleaved.Length / Channels;
        var available = AvailableFrames;
        var frames = Math.Min(requested, _capacityFrames - available);
        var write = Volatile.Read(ref _writeFrames);
        for (int f = 0; f < frames;)
        {
            var pos = (int)((write + f) % _capacityFrames);
            var chunk = Math.Min(frames - f, _capacityFrames - pos);
            interleaved.Slice(f * Channels, chunk * Channels).CopyTo(_buffer.AsSpan(pos * Channels));
            f += chunk;
        }
        Volatile.Write(ref _writeFrames, write + frames);
        if (frames < requested) Diagnostics?.Record(AudioDiagnosticKind.Overflow, requested - frames, available, _capacityFrames);
        return frames;
    }

    /// <summary>読み出す (読み手のスレッド)。足りない分は 0 で埋め、読めたフレーム数を返す。</summary>
    public int Read(Span<float> interleaved, bool reportUnderflow = true)
    {
        var wanted = interleaved.Length / Channels;
        var frames = Math.Min(wanted, AvailableFrames);
        var read = Volatile.Read(ref _readFrames);
        for (int f = 0; f < frames;)
        {
            var pos = (int)((read + f) % _capacityFrames);
            var chunk = Math.Min(frames - f, _capacityFrames - pos);
            _buffer.AsSpan(pos * Channels, chunk * Channels).CopyTo(interleaved.Slice(f * Channels));
            f += chunk;
        }
        interleaved.Slice(frames * Channels).Clear();
        Volatile.Write(ref _readFrames, read + frames);
        if (frames < wanted && reportUnderflow && ReportUnderflow)
            Diagnostics?.Record(AudioDiagnosticKind.Underflow, wanted - frames, frames, _capacityFrames);
        return frames;
    }

    /// <summary>たまりすぎた古いデータを捨て、残りを maxFrames 以下にする (読み手のスレッド)。捨てたフレーム数を返す。</summary>
    public int TrimTo(int maxFrames)
    {
        var excess = AvailableFrames - maxFrames;
        if (excess <= 0) return 0;
        Volatile.Write(ref _readFrames, Volatile.Read(ref _readFrames) + excess);
        if (ReportTrimming) Diagnostics?.Record(AudioDiagnosticKind.LatencyTrim, excess, excess + maxFrames, _capacityFrames);
        return excess;
    }
}
