// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using Tumiki.Audio.Engine;

namespace Tumiki.Audio.Session;

/// <summary>
/// 外部の MIDI クロックに、トランスポートを合わせる (オーディオスレッド)。トランスポートの状態を決める前に、そのブロックの入力を見る。
/// テンポはクロック (F8) の間隔の平均から求め、開始 (FA)・続き (FB)・停止 (FC)・ソングポジション (F2) で再生と位置を動かす。
/// 再生中は、数えたクロックから求めた位置とずれたら、位置を合わせ直す。
/// </summary>
internal sealed class MidiClockFollower(MidiBuffer source, bool followStartStop, int sampleRate) : IEngineTap
{
    /// <summary>
    /// テンポを求めるのに使うクロックの数 (2 拍分)。時刻に直線を当てはめて (最小二乗法)、傾きを間隔とする。
    /// 間隔の平均だと、窓の両端の時刻の揺れがそのまま出て、1 ms の揺れでテンポが 0.5 BPM ほどふらつくため。
    /// </summary>
    const int Window = 48;

    /// <summary>テンポを出し始めるのに要るクロックの数。</summary>
    const int MinimumClocks = 12;

    /// <summary>位置のずれを、これより大きいときだけ直す (4 分音符の数。クロック 2 つ分)。小さな揺れで位置を動かさないため。</summary>
    const double RelocateThresholdPpq = 2.0 / 24;

    readonly long[] _times = new long[Window];
    int _count;
    int _next;
    double _interval;

    long _position;
    long _lastClock = -1;
    long _lastClockSeen = long.MinValue / 2;

    bool _counting;
    double _basePpq;
    long _ticks;

    /// <summary>直近 0.5 秒の間にクロックが届いているか (画面スレッドからも読める)。</summary>
    public bool IsReceiving => Volatile.Read(ref _position) - Volatile.Read(ref _lastClockSeen) < sampleRate / 2;

    public void BeforeTransport(int frames, Transport transport)
    {
        var located = false;
        foreach (ref readonly var m in source.Messages)
        {
            var at = _position + m.Offset;
            switch (m.Status)
            {
                case 0xF8:
                    // 紛れ込んだ余計なクロックは、刻みにも数えない
                    if (!OnClock(at, transport)) break;
                    // 位置を動かしたブロックでは、トランスポートの位置がまだ古いので、ずれを測らない
                    if (_counting && !located && transport.IsPlaying) Relocate(transport, m.Offset);
                    if (_counting) _ticks++;
                    break;
                case 0xFA:
                    transport.Locate(0);
                    located = true;
                    _basePpq = 0;
                    _ticks = 0;
                    _counting = true;
                    if (followStartStop) transport.IsPlaying = true;
                    break;
                case 0xFB:
                    _counting = true;
                    if (followStartStop) transport.IsPlaying = true;
                    break;
                case 0xFC:
                    // 止めた位置を、次の続き (FB) の基準にする
                    _basePpq += _ticks / 24.0;
                    _ticks = 0;
                    _counting = false;
                    if (followStartStop) transport.IsPlaying = false;
                    break;
                case 0xF2:
                    var ppq = (m.Data1 | (m.Data2 << 7)) / 4.0;
                    transport.Locate(ppq);
                    located = true;
                    _basePpq = ppq;
                    _ticks = 0;
                    break;
            }
        }
        Volatile.Write(ref _position, _position + frames);
    }

    public void AfterBlock(int frames, in TransportState state) { }

    /// <summary>クロックを受け取って、テンポを求め直す。余計なクロック (間隔が短すぎる) なら false を返して捨てる。</summary>
    bool OnClock(long at, Transport transport)
    {
        Volatile.Write(ref _lastClockSeen, at);
        var last = _lastClock;
        if (last >= 0)
        {
            var interval = at - last;
            if (interval > sampleRate / 2)
            {
                // しばらく来ていなかった: 前の時刻は使わない (相手が止まっていたか、つなぎ直した)
                ResetWindow();
            }
            else if (_count >= MinimumClocks)
            {
                // 紛れ込んだもの (間隔が半分未満) は捨てる。取りこぼし (1.5 倍超) のあとは、直線がずれるので数え直す
                if (interval < _interval * 0.5) return false;
                if (interval > _interval * 1.5) ResetWindow();
            }
        }
        _lastClock = at;

        _times[_next] = at;
        _next = (_next + 1) % Window;
        if (_count < Window) _count++;
        if (_count < MinimumClocks) return true;

        _interval = FitInterval();
        var tempo = 60.0 * sampleRate / (_interval * 24);
        if (Math.Abs(tempo - transport.Tempo) > 0.01) transport.Tempo = tempo;
        return true;
    }

    void ResetWindow()
    {
        _count = 0;
        _next = 0;
    }

    /// <summary>窓の中のクロックの時刻 (古い順に 0, 1, 2 …番目) に直線を当てはめた傾き (1 クロックあたりのサンプル数)。</summary>
    double FitInterval()
    {
        var first = (_next - _count + Window) % Window;
        var origin = _times[first];
        double sumK = 0, sumT = 0, sumKK = 0, sumKT = 0;
        for (int k = 0; k < _count; k++)
        {
            double t = _times[(first + k) % Window] - origin;
            sumK += k;
            sumT += t;
            sumKK += (double)k * k;
            sumKT += k * t;
        }
        var n = (double)_count;
        return (n * sumKT - sumK * sumT) / (n * sumKK - sumK * sumK);
    }

    /// <summary>このクロック (ブロックの先頭から offset サンプル目) が示す位置と、トランスポートの位置がずれていれば、合わせる。</summary>
    void Relocate(Transport transport, int offset)
    {
        var expectedAtClock = _basePpq + _ticks / 24.0;
        var expectedAtBlockStart = expectedAtClock - offset * transport.Tempo / 60.0 / sampleRate;
        if (Math.Abs(transport.PositionPpq - expectedAtBlockStart) > RelocateThresholdPpq) transport.Locate(Math.Max(0, expectedAtBlockStart));
    }
}
