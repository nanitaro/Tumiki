// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

namespace Tumiki.Audio.Engine;

/// <summary>固定のサンプル数だけ遅らせる (遅延補償用)。メモリはあらかじめ確保する。</summary>
public sealed class DelayLine
{
    readonly float[] _buffer;
    int _position;

    public DelayLine(int delaySamples)
    {
        if (delaySamples <= 0) throw new ArgumentOutOfRangeException(nameof(delaySamples));
        _buffer = new float[delaySamples];
    }

    public int DelaySamples => _buffer.Length;

    public void Process(ReadOnlySpan<float> input, Span<float> output)
    {
        var pos = _position;
        for (int i = 0; i < input.Length; i++)
        {
            var x = input[i];
            output[i] = _buffer[pos];
            _buffer[pos] = x;
            if (++pos == _buffer.Length) pos = 0;
        }
        _position = pos;
    }
}
