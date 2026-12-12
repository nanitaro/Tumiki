// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

namespace Tumiki.Audio.Engine;

/// <summary>1 ブロックの先頭での、テンポと再生の状態。ProcessContext に入れてノードへ渡す。</summary>
/// <param name="PositionSamples">再生位置 (サンプル)。止まっている間は進まない。</param>
/// <param name="PositionPpq">再生位置 (4 分音符の数)。</param>
public readonly record struct TransportState(double Tempo, int TimeSigNumerator, int TimeSigDenominator, bool IsPlaying, long PositionSamples, double PositionPpq)
{
    /// <summary>テンポ 120、4/4、停止中。</summary>
    public static TransportState Default => new(120, 4, 4, false, 0, 0);

    /// <summary>1 小節の長さ (4 分音符の数)。</summary>
    public double BarLengthPpq => 4.0 * TimeSigNumerator / TimeSigDenominator;

    /// <summary>いまの小節の先頭の位置 (4 分音符の数)。</summary>
    public double BarStartPpq => Math.Floor(PositionPpq / BarLengthPpq) * BarLengthPpq;

    /// <summary>ブロックの途中 (先頭から frames サンプル後) の状態。長いブロックを小さく分けて処理するノードが使う。</summary>
    public TransportState Advanced(int frames, int sampleRate) => frames == 0 ? this : this with
    {
        PositionSamples = PositionSamples + frames,
        PositionPpq = IsPlaying ? PositionPpq + frames / (double)sampleRate * Tempo / 60.0 : PositionPpq,
    };
}

/// <summary>
/// グラフ全体で共有するテンポと再生の状態。画面スレッドが設定し、オーディオスレッドが 1 ブロックごとに読んで、再生中は位置を進める。
/// 位置を書くのはオーディオスレッドだけ (巻き戻しは、次のブロックの先頭で反映する)。
/// </summary>
public sealed class Transport
{
    double _tempo = 120;
    int _numerator = 4;
    int _denominator = 4;
    int _playing;
    int _locate;
    long _locateBits;
    long _samples;
    double _ppq;
    int _sampleRate = 48000;

    public double Tempo
    {
        get => Volatile.Read(ref _tempo);
        set
        {
            // NaN は Math.Clamp を素通りするので、捨てて今の値のままにする (オーディオスレッドの計算と保存を壊さないため)
            if (double.IsNaN(value)) return;
            Volatile.Write(ref _tempo, Math.Clamp(value, 20, 400));
        }
    }

    public int TimeSigNumerator
    {
        get => Volatile.Read(ref _numerator);
        set => Volatile.Write(ref _numerator, Math.Clamp(value, 1, 32));
    }

    /// <summary>拍の音符の長さ (1, 2, 4, 8, 16, 32 のどれか)。ほかの値は、近い値にする。</summary>
    public int TimeSigDenominator
    {
        get => Volatile.Read(ref _denominator);
        set => Volatile.Write(ref _denominator, value switch { <= 1 => 1, <= 2 => 2, <= 4 => 4, <= 8 => 8, <= 16 => 16, _ => 32 });
    }

    public bool IsPlaying
    {
        get => Volatile.Read(ref _playing) != 0;
        set => Volatile.Write(ref _playing, value ? 1 : 0);
    }

    /// <summary>いまの位置 (4 分音符の数)。画面の表示用。</summary>
    public double PositionPpq => Volatile.Read(ref _ppq);

    /// <summary>位置を先頭に戻す。</summary>
    public void Rewind() => Locate(0);

    /// <summary>
    /// 位置を ppq (4 分音符の数) へ移す。次のブロックの先頭で反映する (位置を書くのはオーディオスレッドだけにするため)。
    /// 画面スレッドからも、オーディオスレッド (外部の MIDI クロックに合わせるとき) からも呼べる。
    /// </summary>
    public void Locate(double ppq)
    {
        Volatile.Write(ref _locateBits, BitConverter.DoubleToInt64Bits(Math.Max(0, ppq)));
        Volatile.Write(ref _locate, 1);
    }

    /// <summary>ブロックの先頭の状態を返す (オーディオスレッド)。</summary>
    public TransportState Begin()
    {
        if (Interlocked.Exchange(ref _locate, 0) == 1)
        {
            var ppq = BitConverter.Int64BitsToDouble(Volatile.Read(ref _locateBits));
            // サンプルの位置は、今のテンポで一定だったとみなして求める
            _samples = (long)Math.Round(ppq * 60.0 / Tempo * _sampleRate);
            Volatile.Write(ref _ppq, ppq);
        }
        return new TransportState(Tempo, TimeSigNumerator, TimeSigDenominator, IsPlaying, _samples, Volatile.Read(ref _ppq));
    }

    /// <summary>ブロックを処理した後に、再生中なら位置を進める (オーディオスレッド)。</summary>
    public void Advance(int frames, int sampleRate)
    {
        _sampleRate = sampleRate;
        if (!IsPlaying) return;
        _samples += frames;
        Volatile.Write(ref _ppq, Volatile.Read(ref _ppq) + frames / (double)sampleRate * Tempo / 60.0);
    }
}
