// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using Tumiki.Audio.Engine;

namespace Tumiki.Audio.Session;

/// <summary>
/// トランスポートに合わせて、MIDI クロックを送る (オーディオスレッド)。クロック (F8) は 4 分音符あたり 24 回。
/// 再生を始めたら開始 (FA。途中の位置からなら、ソングポジション F2 → 続き FB)、止めたら停止 (FC) を送る。
/// 送り先は MIDI 出力デバイスのブロックで、ブロック内のサンプル位置ごとに予約送信される。
/// </summary>
internal sealed class MidiClockSender(MidiBuffer[] targets, bool sendSongPosition, bool clockWhileStopped, int sampleRate) : IEngineTap
{
    const double TickPpq = 1.0 / 24;

    bool _wasPlaying;
    double _lastEndPpq = double.NaN;
    long _lastTick = long.MinValue;
    double _freePpq;
    double _stoppedPpq = double.NaN;

    public void BeforeTransport(int frames, Transport transport) { }

    public void AfterBlock(int frames, in TransportState state)
    {
        var ppqPerSample = state.Tempo / 60.0 / sampleRate;
        var position = state.PositionPpq;

        if (state.IsPlaying && !_wasPlaying)
        {
            if (position < 1e-6) Add(0, 0xFA);
            else
            {
                if (sendSongPosition) AddSongPosition(position);
                Add(0, 0xFB);
            }
            ResetTicks();
        }
        else if (!state.IsPlaying && _wasPlaying)
        {
            Add(0, 0xFC);
            _stoppedPpq = position;
            ResetTicks();
        }
        else if (state.IsPlaying && !double.IsNaN(_lastEndPpq) && Math.Abs(position - _lastEndPpq) > TickPpq)
        {
            // 再生中に位置が飛んだ (巻き戻しなど): 止めて、位置を知らせて、続きから
            Add(0, 0xFC);
            if (sendSongPosition) AddSongPosition(position);
            Add(0, 0xFB);
            ResetTicks();
        }
        else if (!state.IsPlaying)
        {
            // 止まっている間に位置が変わったら、次に続きから始めるときのために知らせる
            if (sendSongPosition && !double.IsNaN(_stoppedPpq) && Math.Abs(position - _stoppedPpq) > 1e-9) AddSongPosition(position);
            _stoppedPpq = position;
        }
        _wasPlaying = state.IsPlaying;

        double start;
        if (state.IsPlaying)
        {
            start = position;
        }
        else if (clockWhileStopped)
        {
            // 止まっている間は、自分の位相をテンポどおりに進めて刻む
            start = _freePpq;
            _freePpq += frames * ppqPerSample;
        }
        else
        {
            ResetTicks();
            return;
        }

        if (!double.IsNaN(_lastEndPpq) && start < _lastEndPpq - 1e-6) _lastTick = long.MinValue;
        _lastEndPpq = start + frames * ppqPerSample;
        // ブロックの境目の刻みを落とさず、2 回送らないよう、送った刻みの番号を覚える (メトロノームと同じ)
        for (var tick = (long)Math.Ceiling(start / TickPpq - 1e-6); ; tick++)
        {
            var offset = (long)Math.Round((tick * TickPpq - start) / ppqPerSample);
            if (offset >= frames) break;
            if (tick <= _lastTick) continue;
            Add((int)Math.Clamp(offset, 0, frames - 1), 0xF8);
            _lastTick = tick;
        }
    }

    void ResetTicks()
    {
        _lastTick = long.MinValue;
        _lastEndPpq = double.NaN;
    }

    /// <summary>ソングポジション (16 分音符の数、14 ビット)。</summary>
    void AddSongPosition(double ppq)
    {
        var value = (int)Math.Clamp(Math.Round(ppq * 4), 0, 16383);
        foreach (var target in targets) target.Add(new MidiMessage(0, 0xF2, (byte)(value & 0x7F), (byte)(value >> 7)));
    }

    void Add(int offset, byte status)
    {
        foreach (var target in targets) target.Add(new MidiMessage(offset, status, 0, 0));
    }
}
