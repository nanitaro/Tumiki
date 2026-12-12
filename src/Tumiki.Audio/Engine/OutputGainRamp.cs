// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

namespace Tumiki.Audio.Engine;

/// <summary>
/// 出力全体のゲインを、なめらかに変える (パッチを切り替えるとき、出力を短くフェードアウト / フェードインして、プチ音を防ぐ)。
/// <see cref="FadeTo"/> は画面スレッドから、<see cref="Next"/> はオーディオスレッドから呼ぶ (確保なし)。
/// 目標が 0 のあいだは、ゲイン 0 (無音) を掛け続ける。1 に戻りきったら、何も掛けない (<see cref="Next"/> が false)。
/// </summary>
public sealed class OutputGainRamp
{
    // 画面スレッドが書き、オーディオスレッドが読む。順番は、値を書いてから、番号を進める
    float _requestedTarget = 1f;
    int _requestedMilliseconds;
    int _sequence;

    // オーディオスレッドだけが使う
    float _gain = 1f;
    float _target = 1f;
    float _perFrame;
    int _seen;

    /// <summary>目標のゲイン (0〜1) へ、milliseconds かけて変える。0 を渡すと、ブロック 1 つぶんの短さで変わる。</summary>
    public void FadeTo(float target, int milliseconds)
    {
        Volatile.Write(ref _requestedTarget, Math.Clamp(target, 0f, 1f));
        Volatile.Write(ref _requestedMilliseconds, Math.Max(0, milliseconds));
        Interlocked.Increment(ref _sequence);
    }

    /// <summary>
    /// 次のブロック (frames) のゲインの、始めと終わりの値。掛ける必要があれば true (ブロックの中で、from から to へ、直線で変える)。
    /// ゲインが 1 のままで、変える予定もなければ false (何も掛けない)。
    /// </summary>
    public bool Next(int frames, int sampleRate, out float from, out float to)
    {
        var sequence = Volatile.Read(ref _sequence);
        if (sequence != _seen)
        {
            _seen = sequence;
            _target = Volatile.Read(ref _requestedTarget);
            var span = Math.Max(1.0, Volatile.Read(ref _requestedMilliseconds) * sampleRate / 1000.0);
            _perFrame = (float)((_target - _gain) / span);
        }

        from = _gain;
        if (_gain == _target)
        {
            to = _gain;
            return _gain != 1f;
        }
        var next = _gain + _perFrame * frames;
        if (_perFrame == 0f || (_perFrame > 0 && next >= _target) || (_perFrame < 0 && next <= _target)) next = _target;
        _gain = next;
        to = next;
        return true;
    }
}
