// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Buffers.Binary;
using NAudio.Wave;
using Tumiki.Core.Devices;
using Tumiki.Audio.Resources;

namespace Tumiki.Audio.Devices;

internal sealed class PcmOutputConverter
{
    const ulong RandomIncrement = 0x9E3779B97F4A7C15;

    /// <summary>無音のときに止める設定で、ちょうど 0 がこれだけ続いたら止める。少しの 0 で止めたり戻したりすると、雑音が途切れて聞こえるため。</summary>
    internal const int SilenceSamples = 1024;

    enum NoiseKind { Triangular, TriangularHighPass, Rectangular, Gaussian }

    readonly bool _isFloat;
    readonly ulong[] _randomStates;
    readonly double _scale;
    readonly int _paddingBits;
    readonly NoiseKind _noise;
    readonly bool _muteOnSilence;
    // ノイズシェーピングの状態 (チャンネルごと)。オーディオスレッドで確保しないよう、ここで用意する。
    // 誤差の履歴は SoX と同じく 2 回書き、畳み込みを折り返しなしで読めるようにする (長さは係数の 2 倍)。
    readonly double[] _coefs;
    readonly double[] _errors;
    readonly int[] _errorPositions;
    readonly double[] _previousRandom;
    readonly int[] _zeroRuns;

    public PcmOutputConverter(WaveFormat format, AudioDitherMode mode, ulong? seed = null, bool muteOnSilence = false)
    {
        var kind = SampleConverter.GetKind(format);
        if (kind == SampleConverter.SampleKind.Unsupported)
            throw new NotSupportedException($"対応していない出力形式です: {format}");
        if (!Enum.IsDefined(mode)) throw new ArgumentOutOfRangeException(nameof(mode));
        Channels = format.Channels;
        if (Channels <= 0) throw new ArgumentOutOfRangeException(nameof(format));
        BytesPerSample = format.BitsPerSample / 8;
        _isFloat = kind == SampleConverter.SampleKind.Float32;
        var validBits = format is WaveFormatExtensible extensible && extensible.ValidBitsPerSample > 0
            ? extensible.ValidBitsPerSample : format.BitsPerSample;
        if (validBits < 1 || validBits > format.BitsPerSample)
            throw new NotSupportedException($"出力形式の有効ビット数が不正です: {validBits}");
        _scale = Math.ScaleB(1.0, validBits - 1);
        _paddingBits = format.BitsPerSample - validBits;
        // 判定には格納ビット数ではなく有効ビット数を使う（24bit / 32bit格納も対象）。
        DitherEnabled = !_isFloat && validBits < 32 && mode != AudioDitherMode.None;
        _randomStates = DitherEnabled ? new ulong[Channels] : [];
        _coefs = [];
        _errors = [];
        _errorPositions = [];
        _previousRandom = [];
        _zeroRuns = [];
        if (!DitherEnabled)
        {
            DitherDescription = DitherCatalog.Name(AudioDitherMode.None);
            return;
        }

        var initialSeed = seed ?? unchecked((ulong)Random.Shared.NextInt64());
        for (int channel = 0; channel < Channels; channel++)
            _randomStates[channel] = Mix(unchecked(initialSeed + RandomIncrement * (ulong)(channel + 1)));

        // シェーピングの係数がないレートでは、黙って別の係数にせず TPDF にして、それを表示で知らせる。
        var effective = mode;
        string? fallbackNote = null;
        if (DitherCatalog.IsShaped(mode))
        {
            var coefs = DitherCatalog.Coefficients(mode, format.SampleRate);
            if (coefs == null)
            {
                effective = AudioDitherMode.Tpdf;
                fallbackNote = string.Format(Strings.Dither_FallbackNote, DitherCatalog.Name(mode), format.SampleRate);
            }
            else
            {
                _coefs = coefs;
                _errors = new double[Channels * coefs.Length * 2];
                _errorPositions = new int[Channels];
            }
        }
        _noise = effective switch
        {
            AudioDitherMode.Rpdf => NoiseKind.Rectangular,
            AudioDitherMode.TpdfHighPass => NoiseKind.TriangularHighPass,
            AudioDitherMode.Gaussian => NoiseKind.Gaussian,
            // シェーピングも、雑音の加え方は TPDF (誤差の大きさが信号によらなくなる)。
            _ => NoiseKind.Triangular,
        };
        if (_noise == NoiseKind.TriangularHighPass)
        {
            _previousRandom = new double[Channels];
            for (int channel = 0; channel < Channels; channel++) _previousRandom[channel] = NextUniform(channel) - 0.5;
        }
        _muteOnSilence = muteOnSilence;
        if (muteOnSilence) _zeroRuns = new int[Channels];
        DitherDescription = DitherCatalog.Name(effective) + fallbackNote + (muteOnSilence ? Strings.Dither_MuteOnSilenceNote : "");
    }

    public int Channels { get; }
    public int BytesPerSample { get; }
    public bool DitherEnabled { get; }

    /// <summary>実際にかけているディザ (係数がなくて TPDF にしたときは、その理由も)。</summary>
    public string DitherDescription { get; }

    public void ConvertInterleaved(ReadOnlySpan<float> source, Span<byte> destination)
    {
        if (source.Length % Channels != 0 || destination.Length < source.Length * BytesPerSample)
            throw new ArgumentException("出力バッファのフレーム数が一致しません");
        for (int frame = 0; frame < source.Length / Channels; frame++)
            for (int channel = 0; channel < Channels; channel++)
            {
                var index = frame * Channels + channel;
                Write(source[index], channel, destination.Slice(index * BytesPerSample, BytesPerSample));
            }
    }

    public void ConvertChannel(ReadOnlySpan<float> interleaved, int channel, Span<byte> destination)
    {
        if ((uint)channel >= (uint)Channels) throw new ArgumentOutOfRangeException(nameof(channel));
        var frames = interleaved.Length / Channels;
        if (interleaved.Length % Channels != 0 || destination.Length < frames * BytesPerSample)
            throw new ArgumentException("出力バッファのフレーム数が一致しません");
        for (int frame = 0; frame < frames; frame++)
            Write(interleaved[frame * Channels + channel], channel, destination.Slice(frame * BytesPerSample, BytesPerSample));
    }

    void Write(float sample, int channel, Span<byte> destination)
    {
        if (_isFloat)
        {
            BinaryPrimitives.WriteSingleLittleEndian(destination, sample);
            return;
        }
        var scaled = float.IsNaN(sample) ? 0 : (double)sample * _scale;
        if (DitherEnabled) scaled = Dither(scaled, channel, sample == 0);
        else scaled = Math.Round(scaled, MidpointRounding.ToEven);
        var quantized = (long)Math.Clamp(scaled, -_scale, _scale - 1);
        var packed = unchecked((int)(quantized << _paddingBits));
        switch (BytesPerSample)
        {
            case 2:
                BinaryPrimitives.WriteInt16LittleEndian(destination, (short)packed);
                break;
            case 3:
                destination[0] = (byte)packed;
                destination[1] = (byte)(packed >> 8);
                destination[2] = (byte)(packed >> 16);
                break;
            case 4:
                BinaryPrimitives.WriteInt32LittleEndian(destination, packed);
                break;
        }
    }

    /// <summary>ディザを加えて丸めた値 (クリップ前) を返す。</summary>
    double Dither(double scaled, int channel, bool isZero)
    {
        if (_muteOnSilence)
        {
            if (!isZero) _zeroRuns[channel] = 0;
            else if (_zeroRuns[channel] >= SilenceSamples) return 0;
            else if (++_zeroRuns[channel] == SilenceSamples)
            {
                // 止める前の誤差を残すと、戻ったときに古い誤差が混ざるので消す (SoX と同じ)。
                if (_coefs.Length > 0) _errors.AsSpan(channel * _coefs.Length * 2, _coefs.Length * 2).Clear();
                return 0;
            }
        }

        var taps = _coefs.Length;
        var target = scaled;
        if (taps > 0)
        {
            var history = _errors.AsSpan(channel * taps * 2 + _errorPositions[channel], taps);
            for (int k = 0; k < taps; k++) target -= _coefs[k] * history[k];
        }
        var rounded = Math.Round(target + NextNoise(channel), MidpointRounding.ToEven);
        if (taps > 0)
        {
            var position = _errorPositions[channel] == 0 ? taps - 1 : _errorPositions[channel] - 1;
            _errorPositions[channel] = position;
            // 誤差はクリップ前の値から求める。クリップの分を戻すと、フルスケール付近で誤差が膨らみ続けるため。
            // この誤差は丸めとディザの分だけなので、常に ±1.5 LSB に収まる。
            var error = rounded - target;
            var offset = channel * taps * 2;
            _errors[offset + position] = error;
            _errors[offset + position + taps] = error;
        }
        return rounded;
    }

    double NextNoise(int channel)
    {
        switch (_noise)
        {
            case NoiseKind.Rectangular:
                return NextUniform(channel) - 0.5;
            case NoiseKind.TriangularHighPass:
            {
                // 1 つ前の乱数との差。分布は TPDF と同じで、雑音が高域へ寄る。
                var current = NextUniform(channel) - 0.5;
                var noise = current - _previousRandom[channel];
                _previousRandom[channel] = current;
                return noise;
            }
            case NoiseKind.Gaussian:
                // 一様乱数 4 個の和で正規分布に近づけ、標準偏差を 0.5 LSB にする (範囲は ±1.73 LSB に収まる)。
                return (NextUniform(channel) + NextUniform(channel) + NextUniform(channel) + NextUniform(channel) - 2.0) * 0.86602540378443865;
            default:
                return NextUniform(channel) - NextUniform(channel);
        }
    }

    double NextUniform(int channel)
    {
        _randomStates[channel] = unchecked(_randomStates[channel] + RandomIncrement);
        return (Mix(_randomStates[channel]) >> 11) * (1.0 / 9007199254740992.0);
    }

    static ulong Mix(ulong value)
    {
        unchecked
        {
            value = (value ^ (value >> 30)) * 0xBF58476D1CE4E5B9;
            value = (value ^ (value >> 27)) * 0x94D049BB133111EB;
            return value ^ (value >> 31);
        }
    }
}
