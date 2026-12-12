// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

namespace Tumiki.Audio.Session;

/// <summary>「次のパッチ / 前のパッチ」で、移る先の番号を決める (画面にもセッションにも依存しないので、テストできる)。</summary>
public static class PatchStepper
{
    /// <summary>
    /// 今の番号から、steps 歩 (負の数は前) 進んだ先の番号。<paramref name="wrap"/> が false なら、端で止まる (最後の次へ、最初の前へは、動かない)。
    /// true なら、反対の端へ回る。パッチがなければ -1。今の番号が範囲の外 (まだパッチを使っていない、など) なら、範囲に収めてから進める。
    /// </summary>
    public static int Resolve(int current, int steps, int count, bool wrap)
    {
        if (count <= 0) return -1;
        var from = Math.Clamp(current, 0, count - 1);
        if (!wrap) return Math.Clamp(from + steps, 0, count - 1);
        // 負の数でも、0〜count-1 に収める
        return (((from + steps) % count) + count) % count;
    }
}