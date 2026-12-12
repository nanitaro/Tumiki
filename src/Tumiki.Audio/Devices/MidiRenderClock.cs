// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Diagnostics;

namespace Tumiki.Audio.Devices;

/// <summary>
/// MIDIの受信時刻を、先読みを含む連続した音声のサンプル位置へ対応付ける。
/// まとめて生成する各ブロックで基準を取り直さず、トランスポートの停止・巻き戻しからも独立させる。
/// <para>
/// 入力の遅れ (DelayFrames) は、初めは安全側の推定値を使い、Observe で実際の先読みを測って、間に合う最小の量へ追従させる。
/// オーディオデバイスの水晶と PC の時計 (Stopwatch) は少しずつずれるので、固定の基準のままだと、ずれが時間とともにたまる。
/// 先読みを測り続けることで、入力の遅れも、出力の送信時刻も、そのずれに合わせる。
/// </para>
/// Observe / SampleAt / TimestampAt はオーディオスレッドだけが呼ぶ。画面から読むのは DelayFrames と LatencyFrames だけ。
/// </summary>
internal sealed class MidiRenderClock
{
    /// <summary>時刻の取り方の誤差の分の余裕。</summary>
    const double MarginSeconds = 0.0005;

    /// <summary>先読みの最大・最小を見る窓 (2 つのバケツで、直近 1〜2 秒を見る)。</summary>
    const double BucketSeconds = 1.0;

    /// <summary>遅れを下げるときの速さ (ブロック長に対する割合)。イベントの間隔の詰まりは、これ以下で、聞いて分からない。</summary>
    const double ShrinkRatio = 0.005;

    /// <summary>出力の送信時刻に使うずれを、ならす時定数。急に送る時刻が動かないようにする。</summary>
    const double DriftSeconds = 10.0;

    /// <summary>ずれの基準を取るまでの間、先読みの最小値を記録する区間の長さ。</summary>
    const double SliceSeconds = 0.1;

    /// <summary>
    /// ずれの基準を取るとき、一番高い区間より「1 ブロック + これ」以上低い区間は、乱れたものとして除く。
    /// 先読みは、ブロック単位で作るので、ふだんでも区間ごとに 1 ブロックほど揺れる (コールバックの周期とブロック長がそろわないとき)。
    /// </summary>
    const double DisturbedSeconds = 0.002;

    /// <summary>区間の最小値を記録する数 (落ち着くまでの約 2〜3 秒分。オーディオスレッドで確保しないよう、先に用意する)。</summary>
    const int MaxSlices = 64;

    readonly int _initialDelay;
    long _origin;
    double _delay;
    double _drift;

    long _previousTimestamp;
    bool _hasPrevious;
    long _bucketStart;
    int _bucketsCompleted;
    double _maxNeed, _previousMaxNeed;
    double _minLead, _previousMinLead;
    bool _settled;
    double _leadBaseline;

    readonly double[] _sliceMins = new double[MaxSlices];
    int _sliceCount;
    long _sliceStart;
    double _sliceMin;
    int _sliceBlock;

    public MidiRenderClock(int sampleRate, int delayFrames)
    {
        SampleRate = sampleRate;
        _initialDelay = delayFrames;
        _delay = delayFrames;
    }

    public int SampleRate { get; }

    /// <summary>入力の受信時刻から、そのイベントを置くサンプル位置までの遅れ (フレーム)。</summary>
    public int DelayFrames => (int)Math.Ceiling(Volatile.Read(ref _delay));

    /// <summary>出力の送信時刻に入れている、デバイスの時計のずれ (フレーム)。</summary>
    public double DriftFrames => Volatile.Read(ref _drift);

    /// <summary>
    /// 今回のブロックで遅れを下げた量 (フレーム。切り上げ)。前のブロックで次へ回したイベントが、この分だけ前のブロックに入ることがある。
    /// その程度のずれは、遅れとして数えない。
    /// </summary>
    public int LateToleranceFrames { get; private set; }

    /// <summary>MIDI 入力が音 (と MIDI 出力) になるまでの遅れのおおよそ (フレーム)。表示用。遅れがマイナスになることはないので、0 未満は出さない。</summary>
    public double LatencyFrames => Math.Max(0, DelayFrames - DriftFrames);

    double _lowLatencyMin, _lowLatencyMax;

    /// <summary>
    /// 低遅延の入力 (ブロックの先頭に置く) の遅れの最小 (フレーム)。表示用。
    /// ブロックを作る直前に届いたものが、先読みの分 (直近 1〜2 秒の最小) だけ遅れる。落ち着くまでは 0。
    /// </summary>
    public double LowLatencyMinFrames => Volatile.Read(ref _lowLatencyMin);

    /// <summary>
    /// 低遅延の入力の遅れの最大 (フレーム)。表示用。前のブロックの直後に届いたものが、必要な先読みの最大だけ遅れる。
    /// 安定 (DelayFrames) との差は、余裕の分だけ。平均では、コールバックの間隔の半分ほど短い。
    /// </summary>
    public double LowLatencyMaxFrames => Volatile.Read(ref _lowLatencyMax);

    public void Start(long timestamp)
    {
        _origin = timestamp;
        Volatile.Write(ref _delay, _initialDelay);
        Volatile.Write(ref _drift, 0);
        Volatile.Write(ref _lowLatencyMin, 0);
        Volatile.Write(ref _lowLatencyMax, 0);
        _hasPrevious = false;
        _bucketStart = timestamp;
        _bucketsCompleted = 0;
        _maxNeed = double.MinValue;
        _minLead = double.MaxValue;
        _settled = false;
        _sliceCount = 0;
        _sliceStart = timestamp;
        _sliceMin = double.MaxValue;
        _sliceBlock = 0;
        LateToleranceFrames = 0;
    }

    /// <summary>
    /// サンプル 0 が鳴り始める時刻を、timestamp に置き直す。デバイスへ最初のバッファを渡し終えたとき (オーディオスレッド) に 1 回だけ呼ぶ。
    /// <para>
    /// Start の時刻は最初のブロックを作り始めた時刻だが、デバイスは最初のバッファを埋め終えてから鳴り始める (WASAPI は埋めてから Start)。
    /// 最初の処理は重いことがあり (S-MU2000 で、22.7 ms のバッファを埋めるのに 82 ms かかった)、その分だけ測る先読みが小さく、マイナスになった。
    /// すると目標の遅れもマイナスになって、表示の遅れが 20 ms ほどから 0 へ下がって張り付き、MIDI 出力も音より早く送っていた。
    /// </para>
    /// 置き直す前の測定は、古い基準によるものなので捨てて、測り直す (遅れは、初期値のまま)。
    /// </summary>
    public void Rebase(long timestamp)
    {
        _origin = timestamp;
        // 鳴り始めるまでの空き (最初のバッファを埋めてから、次のコールバックまで) は、要る遅れに入れない。
        // その間に届いたイベントは、SampleAt が鳴り始めの時刻に寄せる。
        _hasPrevious = false;
        _bucketStart = timestamp;
        _bucketsCompleted = 0;
        _maxNeed = double.MinValue;
        _minLead = double.MaxValue;
        _settled = false;
        _sliceCount = 0;
        _sliceStart = timestamp;
        _sliceMin = double.MaxValue;
        _sliceBlock = 0;
    }

    /// <summary>
    /// ブロックの始めに呼ぶ。renderedFrames はこのブロックの先頭の連続サンプル位置、blockTimestamp はこのブロックを始めた時刻。
    /// </summary>
    public void Observe(long renderedFrames, int frames, long blockTimestamp)
    {
        // 前のブロックで取り出したあとに届いたイベントは、このブロックで初めて取り出される。
        // それをこのブロックより前に置かないために要る遅れ。まとめて作るときの最初のブロックでは、前のまとまりからの間の分だけ大きい。
        var lead = renderedFrames - Nominal(blockTimestamp);
        var need = renderedFrames - Nominal(_hasPrevious ? _previousTimestamp : blockTimestamp);
        _previousTimestamp = blockTimestamp;
        _hasPrevious = true;

        if (blockTimestamp - _bucketStart >= BucketSeconds * Stopwatch.Frequency)
        {
            _previousMaxNeed = _maxNeed;
            _previousMinLead = _minLead;
            _maxNeed = double.MinValue;
            _minLead = double.MaxValue;
            _bucketStart = blockTimestamp;
            _bucketsCompleted++;
        }
        _maxNeed = Math.Max(_maxNeed, need);
        _minLead = Math.Min(_minLead, lead);
        if (!_settled) RecordSlice(lead, blockTimestamp, frames);

        // 最初のバケツは、立ち上がり (キューを満たすまで) を含むので、2 つ目がそろうまでは初期値のままにする。
        if (_bucketsCompleted < 2) return;
        var maxNeed = Math.Max(_maxNeed, _previousMaxNeed);
        var minLead = Math.Min(_minLead, _previousMinLead);
        var target = maxNeed + MarginSeconds * SampleRate;

        if (!_settled)
        {
            _leadBaseline = Baseline();
            _settled = true;
        }
        var delay = _delay;
        LateToleranceFrames = 0;
        if (target > delay)
        {
            // 足りないとイベントが遅れて揺れるので、すぐ上げる。
            delay = target;
        }
        else
        {
            // 下げるのは少しずつ。キューに残っているイベントも同じだけ前へ動くので、一気に下げると遅れたイベントが出る。
            var shrunk = Math.Max(target, delay - frames * ShrinkRatio);
            LateToleranceFrames = (int)Math.Ceiling(delay - shrunk);
            delay = shrunk;
        }
        Volatile.Write(ref _delay, delay);

        // 先読みの最小値が基準から動いた分を、時計のずれとみなす。
        var alpha = Math.Min(1.0, frames / (DriftSeconds * SampleRate));
        Volatile.Write(ref _drift, _drift + (minLead - _leadBaseline - _drift) * alpha);

        // 低遅延の入力の遅れの範囲。安定の LatencyFrames と同じく、時計のずれの分を引く。
        Volatile.Write(ref _lowLatencyMin, Math.Max(0, minLead - _drift));
        Volatile.Write(ref _lowLatencyMax, Math.Max(0, maxNeed - _drift));
    }

    /// <summary>落ち着くまでの間、短い区間ごとに、先読みの最小値を記録する。</summary>
    void RecordSlice(double lead, long blockTimestamp, int frames)
    {
        _sliceBlock = Math.Max(_sliceBlock, frames);
        if (blockTimestamp - _sliceStart >= SliceSeconds * Stopwatch.Frequency)
        {
            if (_sliceMin != double.MaxValue && _sliceCount < MaxSlices) _sliceMins[_sliceCount++] = _sliceMin;
            _sliceStart = blockTimestamp;
            _sliceMin = double.MaxValue;
        }
        _sliceMin = Math.Min(_sliceMin, lead);
    }

    /// <summary>
    /// ずれの基準 (ふだんの先読みの最小値)。処理が乱れると先読みは減るだけで、増えることはない (キューより先へは作らない) ので、
    /// 一番高い区間より明らかに低い区間 (処理の乱れ、止まったデバイス、開始時の充填) を除いて、残りの最小値を使う。
    /// 一度だけ取った最小値をそのまま使うと、その間の乱れで基準が低く固まり、表示の遅れがマイナスになって、MIDI 出力も早く送っていた。
    /// </summary>
    double Baseline()
    {
        if (_sliceMin != double.MaxValue && _sliceCount < MaxSlices) _sliceMins[_sliceCount++] = _sliceMin;
        _sliceMin = double.MaxValue;
        // 最初の区間は、開始時の充填 (サンプル 0 から作り始める) で、必ず低いので使わない
        const int first = 1;
        if (_sliceCount <= first) return Math.Min(_minLead, _previousMinLead);
        var highest = double.MinValue;
        for (int i = first; i < _sliceCount; i++) highest = Math.Max(highest, _sliceMins[i]);
        var floor = highest - _sliceBlock - DisturbedSeconds * SampleRate;
        var baseline = highest;
        for (int i = first; i < _sliceCount; i++)
            if (_sliceMins[i] >= floor) baseline = Math.Min(baseline, _sliceMins[i]);
        return baseline;
    }

    /// <summary>連続サンプル位置の送信予定時刻。入力の先読み量は差し引かず、デバイスの時計のずれだけを直す。</summary>
    public long TimestampAt(long sample) => _origin +
        (long)Math.Round((sample - _drift) * Stopwatch.Frequency / SampleRate, MidpointRounding.AwayFromZero);

    /// <summary>
    /// 受信時刻を置くサンプル位置。鳴り始める前 (基準より前) に届いたものは、鳴り始めた時刻に届いたものとして扱う
    /// (<see cref="Rebase"/> で基準を後ろへ動かしたとき、その前に届いたイベントを遅延として数えないため)。
    /// </summary>
    public long SampleAt(long timestamp) => DelayFrames +
        (long)Math.Round(Math.Max(0, timestamp - _origin) * (double)SampleRate / Stopwatch.Frequency, MidpointRounding.AwayFromZero);

    double Nominal(long timestamp) => (timestamp - _origin) * (double)SampleRate / Stopwatch.Frequency;
}
