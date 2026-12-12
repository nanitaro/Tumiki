// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

namespace Tumiki.Audio.Nodes;

/// <summary>
/// ラウドネスの計算 (ITU-R BS.1770-4 / EBU R128 / EBU Tech 3342)。ステレオ (左右の重みはどちらも 1)。
/// Momentary (400 ms)、Short-term (3 秒)、Integrated (絶対ゲート −70 LUFS、相対ゲート −10 LU)、LRA、True Peak。
/// 計算はオーディオスレッド 1 つが <see cref="Process"/> で進め、結果は 100 ms ごとに更新する (確保なし。ゲートの統計は、
/// 0.1 LU 刻みのヒストグラムなので、メモリは一定)。結果は、どのスレッドからも読める。
/// </summary>
public sealed class LoudnessMeter
{
    /// <summary>100 ms の小ブロックいくつで、400 ms (Momentary) と 3 秒 (Short-term) か。</summary>
    const int MomentaryBlocks = 4, ShortTermBlocks = 30;

    readonly int _blockSamples;
    readonly Biquad[] _shelf = [new(), new()];
    readonly Biquad[] _highPass = [new(), new()];
    readonly TruePeakDetector[] _truePeak = [new(), new()];
    readonly double[] _blocks = new double[ShortTermBlocks]; // 100 ms ごとの平均二乗 (左右の合計) のリング
    readonly LoudnessHistogram _gated = new();
    readonly LoudnessHistogram _range = new();
    int _blockFill;
    double _blockSum;
    int _blockCount;
    int _next;
    double _maxTruePeak;

    // 結果 (読み手は別のスレッド)
    double _momentary = double.NaN, _shortTerm = double.NaN, _integrated = double.NaN, _range_ = double.NaN, _truePeakDb = double.NaN;

    public LoudnessMeter(int sampleRate)
    {
        SampleRate = sampleRate;
        _blockSamples = Math.Max(1, (int)Math.Round(sampleRate * 0.1));
        // K 特性: 高域を持ち上げるシェルフ + 低域を切るハイパス (係数は、サンプルレートごとに規格の式から作る)
        foreach (var b in _shelf) b.SetShelf(sampleRate);
        foreach (var b in _highPass) b.SetHighPass(sampleRate);
    }

    public int SampleRate { get; }

    /// <summary>直近 400 ms のラウドネス (LUFS)。まだ測れていなければ NaN。</summary>
    public double Momentary => Volatile.Read(ref _momentary);

    /// <summary>直近 3 秒のラウドネス (LUFS)。まだ測れていなければ NaN。</summary>
    public double ShortTerm => Volatile.Read(ref _shortTerm);

    /// <summary>リセットからの全体のラウドネス (LUFS。ゲートつき)。測れていなければ NaN。</summary>
    public double Integrated => Volatile.Read(ref _integrated);

    /// <summary>ラウドネスレンジ (LU)。測れていなければ NaN。</summary>
    public double LoudnessRange => Volatile.Read(ref _range_);

    /// <summary>リセットからの True Peak (dBTP)。測れていなければ NaN。</summary>
    public double TruePeakDb => Volatile.Read(ref _truePeakDb);

    /// <summary>測り直す。オーディオスレッド (または、ほかのスレッドが触っていないとき) から呼ぶ。</summary>
    public void Reset()
    {
        foreach (var b in _shelf) b.Clear();
        foreach (var b in _highPass) b.Clear();
        foreach (var t in _truePeak) t.Clear();
        Array.Clear(_blocks);
        _gated.Clear();
        _range.Clear();
        _blockFill = 0;
        _blockSum = 0;
        _blockCount = 0;
        _next = 0;
        _maxTruePeak = 0;
        Volatile.Write(ref _momentary, double.NaN);
        Volatile.Write(ref _shortTerm, double.NaN);
        Volatile.Write(ref _integrated, double.NaN);
        Volatile.Write(ref _range_, double.NaN);
        Volatile.Write(ref _truePeakDb, double.NaN);
    }

    /// <summary>左右の入力を測る (同じ長さ)。</summary>
    public void Process(ReadOnlySpan<float> left, ReadOnlySpan<float> right)
    {
        var peakBefore = _maxTruePeak;
        for (int i = 0; i < left.Length; i++)
        {
            double l = left[i], r = right[i];
            _maxTruePeak = Math.Max(_maxTruePeak, Math.Max(_truePeak[0].Feed((float)l), _truePeak[1].Feed((float)r)));
            var yl = _highPass[0].Process(_shelf[0].Process(l));
            var yr = _highPass[1].Process(_shelf[1].Process(r));
            _blockSum += yl * yl + yr * yr;
            if (++_blockFill >= _blockSamples) FinishBlock();
        }
        if (_maxTruePeak != peakBefore)
            Volatile.Write(ref _truePeakDb, _maxTruePeak > 0 ? 20 * Math.Log10(_maxTruePeak) : double.NaN);
    }

    void FinishBlock()
    {
        _blocks[_next] = _blockSum / _blockFill; // 100 ms の、平均二乗 (左右の合計)
        _next = (_next + 1) % ShortTermBlocks;
        _blockCount = Math.Min(_blockCount + 1, ShortTermBlocks);
        _blockFill = 0;
        _blockSum = 0;

        if (_blockCount >= MomentaryBlocks)
        {
            var momentary = MeanOfLast(MomentaryBlocks);
            Volatile.Write(ref _momentary, LoudnessHistogram.ToLoudness(momentary));
            // 400 ms のブロックを、100 ms ずつずらして (75% 重ねて) ゲートの統計に入れる
            _gated.Add(momentary);
            Volatile.Write(ref _integrated, _gated.Integrated());
        }
        if (_blockCount >= ShortTermBlocks)
        {
            var shortTerm = MeanOfLast(ShortTermBlocks);
            Volatile.Write(ref _shortTerm, LoudnessHistogram.ToLoudness(shortTerm));
            _range.Add(shortTerm);
            Volatile.Write(ref _range_, _range.Range());
        }
    }

    /// <summary>直近 count 個の小ブロックの、平均二乗の平均。</summary>
    double MeanOfLast(int count)
    {
        double sum = 0;
        for (int k = 1; k <= count; k++) sum += _blocks[(_next - k + ShortTermBlocks) % ShortTermBlocks];
        return sum / count;
    }

    /// <summary>二次のフィルタ (直接形 II 転置)。</summary>
    sealed class Biquad
    {
        double _b0 = 1, _b1, _b2, _a1, _a2, _z1, _z2;

        /// <summary>K 特性の、高域のシェルフ (規格の係数を、サンプルレートに合わせて計算し直す)。</summary>
        public void SetShelf(int fs)
        {
            const double f0 = 1681.974450955533, gain = 3.999843853973347, q = 0.7071752369554196;
            var k = Math.Tan(Math.PI * f0 / fs);
            var vh = Math.Pow(10, gain / 20);
            var vb = Math.Pow(vh, 0.4996667741545416);
            var a0 = 1 + k / q + k * k;
            _b0 = (vh + vb * k / q + k * k) / a0;
            _b1 = 2 * (k * k - vh) / a0;
            _b2 = (vh - vb * k / q + k * k) / a0;
            _a1 = 2 * (k * k - 1) / a0;
            _a2 = (1 - k / q + k * k) / a0;
        }

        /// <summary>K 特性の、低域を切るハイパス (RLB)。</summary>
        public void SetHighPass(int fs)
        {
            const double f0 = 38.13547087602444, q = 0.5003270373238773;
            var k = Math.Tan(Math.PI * f0 / fs);
            var a0 = 1 + k / q + k * k;
            _b0 = 1;
            _b1 = -2;
            _b2 = 1;
            _a1 = 2 * (k * k - 1) / a0;
            _a2 = (1 - k / q + k * k) / a0;
        }

        public double Process(double x)
        {
            var y = _b0 * x + _z1;
            _z1 = _b1 * x - _a1 * y + _z2;
            _z2 = _b2 * x - _a2 * y;
            return y;
        }

        public void Clear() => _z1 = _z2 = 0;
    }

    /// <summary>
    /// True Peak: 4 倍にオーバーサンプリングして (49 タップの窓つき sinc を 4 つの位相に分ける)、サンプルの間のピークも見る。
    /// 規格 (Annex 2) の 48 タップの係数そのものではなく、近い特性の自前の係数 (位相 0 が元のサンプルに一致する)。
    /// </summary>
    sealed class TruePeakDetector
    {
        const int Taps = 49, Phases = 4, History = 13;
        static readonly double[][] s_phases = BuildPhases();
        readonly double[] _history = new double[History];
        int _pos;

        static double[][] BuildPhases()
        {
            var h = new double[Taps];
            for (int n = 0; n < Taps; n++)
            {
                var t = (n - (Taps - 1) / 2.0) / Phases;
                var sinc = Math.Abs(t) < 1e-12 ? 1 : Math.Sin(Math.PI * t) / (Math.PI * t);
                var w = 0.42 - 0.5 * Math.Cos(2 * Math.PI * n / (Taps - 1)) + 0.08 * Math.Cos(4 * Math.PI * n / (Taps - 1));
                h[n] = sinc * w;
            }
            var phases = new double[Phases][];
            for (int p = 0; p < Phases; p++)
            {
                phases[p] = new double[History];
                for (int j = 0; j < History; j++)
                {
                    var n = j * Phases + p;
                    phases[p][j] = n < Taps ? h[n] : 0;
                }
            }
            return phases;
        }

        /// <summary>1 サンプルを入れて、そこで出る 4 つの補間値の絶対値の最大を返す。</summary>
        public double Feed(float sample)
        {
            _pos = (_pos + 1) % History;
            _history[_pos] = sample;
            var peak = 0.0;
            for (int p = 0; p < Phases; p++)
            {
                double acc = 0;
                var taps = s_phases[p];
                for (int j = 0; j < History; j++) acc += taps[j] * _history[(_pos - j + History) % History];
                peak = Math.Max(peak, Math.Abs(acc));
            }
            return peak;
        }

        public void Clear()
        {
            Array.Clear(_history);
            _pos = 0;
        }
    }
}

/// <summary>
/// ラウドネスの統計用のヒストグラム (−70 〜 +10 LUFS を 0.1 LU 刻み)。ブロックの数が増えても、メモリが一定。
/// 各ビンは、エネルギーの合計と個数を持つ (ビンの中の平均は正確で、ゲートの境目だけがビンの粒度になる)。
/// </summary>
sealed class LoudnessHistogram
{
    const double Min = -70, Step = 0.1;
    const int Bins = 800;
    readonly double[] _energy = new double[Bins];
    readonly long[] _count = new long[Bins];

    public static double ToLoudness(double meanSquare) => meanSquare > 0 ? -0.691 + 10 * Math.Log10(meanSquare) : double.NegativeInfinity;

    public void Clear()
    {
        Array.Clear(_energy);
        Array.Clear(_count);
    }

    /// <summary>ブロックのエネルギー (平均二乗) を足す。絶対ゲート (−70 LUFS 以下) は、捨てる。</summary>
    public void Add(double meanSquare)
    {
        var loudness = ToLoudness(meanSquare);
        if (!(loudness > Min)) return;
        var bin = Math.Min(Bins - 1, (int)((loudness - Min) / Step));
        _energy[bin] += meanSquare;
        _count[bin]++;
    }

    /// <summary>ビン <paramref name="from"/> 以上の、エネルギーの平均 (ブロックがなければ NaN)。</summary>
    double MeanEnergy(int from, out long count)
    {
        double sum = 0;
        count = 0;
        for (int i = Math.Max(0, from); i < Bins; i++)
        {
            sum += _energy[i];
            count += _count[i];
        }
        return count == 0 ? double.NaN : sum / count;
    }

    static int BinOf(double loudness) => (int)Math.Ceiling((loudness - Min) / Step);

    /// <summary>Integrated: 絶対ゲートを通ったブロックの平均から 10 LU 下を、相対ゲートにして、もう一度平均する。</summary>
    public double Integrated()
    {
        var absolute = MeanEnergy(0, out _);
        if (double.IsNaN(absolute)) return double.NaN;
        var relative = MeanEnergy(BinOf(ToLoudness(absolute) - 10), out _);
        return double.IsNaN(relative) ? double.NaN : ToLoudness(relative);
    }

    /// <summary>
    /// LRA: 絶対ゲートを通ったショートタームの値の平均から 20 LU 下を相対ゲートにして、残りの分布の、95% 点と 10% 点の差。
    /// </summary>
    public double Range()
    {
        var absolute = MeanEnergy(0, out _);
        if (double.IsNaN(absolute)) return double.NaN;
        var from = Math.Max(0, BinOf(ToLoudness(absolute) - 20));
        MeanEnergy(from, out var total);
        if (total == 0) return double.NaN;
        return Percentile(from, total, 0.95) - Percentile(from, total, 0.10);
    }

    double Percentile(int from, long total, double p)
    {
        var target = (long)Math.Floor(p * (total - 1)); // 小さいほうから数えて (0 始まり)、何番目か
        long seen = 0;
        for (int i = from; i < Bins; i++)
        {
            seen += _count[i];
            if (seen > target) return ToLoudness(_energy[i] / _count[i]);
        }
        return double.NaN;
    }
}
