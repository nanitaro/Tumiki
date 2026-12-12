// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Text.Json.Nodes;
using NAudio.Dsp;
using Tumiki.Audio.Engine;
using Tumiki.Core.Graph;

namespace Tumiki.Audio.Nodes;

/// <summary>アナライザーで見るチャンネル。</summary>
public enum AnalyzerChannel
{
    Left,
    Right,
    Mix,
}

/// <summary>
/// アナライザー (スペクトラム / 波形)。音はそのまま通し、最近の音をチャンネルごとのリングにためる。
/// 解析と描画は画面スレッドで行う (オーディオスレッドでは書くだけで、メモリも確保しない)。
/// 表示の設定 (表示の種類、FFT の長さなど) は画面だけで使うので、変えてもノードは作り直さない。
/// </summary>
public sealed class AnalyzerNode : IAudioNode
{
    public const string TypeId = "util.analyzer";

    /// <summary>ためておくサンプル数 (チャンネルごと)。FFT の最大の長さ (8192) より大きくして、読む間に書かれても重ならないようにする。</summary>
    public const int RingLength = 16384;

    readonly float[][] _rings = [new float[RingLength], new float[RingLength]];
    long _written;
    int _sampleRate = 48000;

    public AnalyzerNode(JsonObject settings)
    {
        Ports =
        [
            PortInfo.AudioIn("in1", "L"), PortInfo.AudioIn("in2", "R"),
            PortInfo.AudioOut("out1", "L"), PortInfo.AudioOut("out2", "R"),
        ];
    }

    public IReadOnlyList<PortInfo> Ports { get; }

    public int SampleRate => Volatile.Read(ref _sampleRate);

    /// <summary>これまでに書いたサンプル数 (画面が、新しい音が来ているかを知るため)。</summary>
    public long Written => Volatile.Read(ref _written);

    public bool TryApplySettings(JsonObject settings) => true;

    public void Prepare(EngineFormat format) => Volatile.Write(ref _sampleRate, format.SampleRate);

    public void Process(ProcessContext context)
    {
        var frames = context.Frames;
        var start = _written;
        for (int c = 0; c < 2; c++)
        {
            var input = context.Input(c);
            input.CopyTo(context.Output(c));
            var ring = _rings[c];
            var index = (int)(start % RingLength);
            var first = Math.Min(frames, RingLength - index);
            input[..first].CopyTo(ring.AsSpan(index));
            if (first < frames) input[first..].CopyTo(ring);
        }
        Volatile.Write(ref _written, start + frames);
    }

    /// <summary>最新の dest.Length サンプルを写す (画面スレッド)。まだそれだけたまっていなければ、足りない前の部分は 0 にする。</summary>
    public void CopyLatest(AnalyzerChannel channel, Span<float> dest)
    {
        var length = Math.Min(dest.Length, RingLength);
        var end = Written;
        dest.Clear();
        for (int i = 0; i < length; i++)
        {
            var position = end - length + i;
            if (position < 0) continue;
            var index = (int)(position % RingLength);
            dest[dest.Length - length + i] = channel switch
            {
                AnalyzerChannel.Left => _rings[0][index],
                AnalyzerChannel.Right => _rings[1][index],
                _ => 0.5f * (_rings[0][index] + _rings[1][index]),
            };
        }
    }

    public void Dispose() { }
}

/// <summary>スペクトラムの計算 (画面スレッドで使う)。長さごとに作り、作業用の配列を使い回す。</summary>
public sealed class SpectrumCalculator
{
    readonly Complex[] _buffer;
    readonly float[] _window;
    readonly int _log2;
    readonly float _scale;

    public SpectrumCalculator(int size)
    {
        if (size < 16 || (size & (size - 1)) != 0) throw new ArgumentException("FFT の長さは 2 のべき乗にしてください", nameof(size));
        Size = size;
        _log2 = (int)Math.Log2(size);
        _buffer = new Complex[size];
        _window = new float[size];
        double sum = 0;
        for (int i = 0; i < size; i++)
        {
            _window[i] = (float)FastFourierTransform.HannWindow(i, size);
            sum += _window[i];
        }
        // フルスケールのサインが 0 dB になるように: 振幅 A のサインのビンの大きさは A × (窓の和) / 2
        _scale = (float)(2.0 / sum);
    }

    public int Size { get; }

    /// <summary>samples (長さ Size) のスペクトラムを、ビンごとの dBFS で magnitudesDb (長さ Size / 2) に書く。</summary>
    public void Compute(ReadOnlySpan<float> samples, Span<float> magnitudesDb)
    {
        if (samples.Length < Size) throw new ArgumentException($"サンプルが FFT の長さ ({Size}) より短いです ({samples.Length})", nameof(samples));
        if (magnitudesDb.Length < Size / 2) throw new ArgumentException($"結果の置き場が短いです ({magnitudesDb.Length})", nameof(magnitudesDb));
        for (int i = 0; i < Size; i++)
        {
            _buffer[i].X = samples[i] * _window[i];
            _buffer[i].Y = 0;
        }
        FastFourierTransform.FFT(true, _log2, _buffer);
        // NAudio の順方向の FFT は 1/N をかけて返すので、N をかけ戻してから正規化する
        for (int i = 0; i < Size / 2; i++)
        {
            var re = _buffer[i].X * Size;
            var im = _buffer[i].Y * Size;
            var magnitude = MathF.Sqrt(re * re + im * im) * _scale;
            magnitudesDb[i] = magnitude <= 1e-10f ? -200f : 20f * MathF.Log10(magnitude);
        }
    }

    /// <summary>
    /// ビンごとの dB を、対数の周波数軸 (minHz からナイキストまで) の columns 個の列にまとめる (列の中の最大値)。
    /// ビンのない列は、左の列の値を使う (低い周波数は列よりビンがまばらなため)。
    /// </summary>
    public static void ToColumns(ReadOnlySpan<float> magnitudesDb, int sampleRate, Span<float> columns, double minHz = 20)
    {
        var bins = magnitudesDb.Length;
        var nyquist = sampleRate / 2.0;
        var binHz = nyquist / bins;
        var logMin = Math.Log10(minHz);
        var logRange = Math.Log10(nyquist) - logMin;
        columns.Fill(float.NegativeInfinity);
        for (int b = 1; b < bins; b++)
        {
            var hz = b * binHz;
            if (hz < minHz) continue;
            var column = (int)((Math.Log10(hz) - logMin) / logRange * columns.Length);
            if (column >= columns.Length) column = columns.Length - 1;
            columns[column] = Math.Max(columns[column], magnitudesDb[b]);
        }
        var last = -200f;
        for (int c = 0; c < columns.Length; c++)
        {
            if (float.IsNegativeInfinity(columns[c])) columns[c] = last;
            else last = columns[c];
        }
    }
}

/// <summary>波形の表示の始まりを決める (画面スレッドで使う)。</summary>
public static class ScopeTrigger
{
    /// <summary>
    /// samples の中で、そこから length サンプル取れる、いちばん新しい立ち上がりのゼロ交差 (負から 0 以上へ) の位置。
    /// 見つからなければ、末尾から length の位置 (波形が流れて見えるが、無音や直流でも何か出す)。
    /// </summary>
    public static int Find(ReadOnlySpan<float> samples, int length)
    {
        var latest = samples.Length - length;
        if (latest <= 0) return 0;
        for (int i = latest; i > 0; i--)
        {
            if (samples[i - 1] < 0 && samples[i] >= 0) return i;
        }
        return latest;
    }
}
