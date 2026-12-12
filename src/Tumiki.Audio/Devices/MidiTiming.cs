// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

namespace Tumiki.Audio.Devices;

public static class MidiTiming
{
    /// <summary>
    /// 届いた時刻を、今のブロックの中のサンプル位置に変換する。
    /// ブロックの開始時刻の直前の「1 ブロック分の時間」を、今のブロックに写す (1 ブロック遅れるが、間隔は保たれる)。
    /// </summary>
    public static int OffsetFor(long ticks, long blockStart, int frames, int sampleRate, long ticksPerSecond)
    {
        var windowTicks = (double)frames / sampleRate * ticksPerSecond;
        var offset = (int)((ticks - (blockStart - windowTicks)) / windowTicks * frames);
        return Math.Clamp(offset, 0, frames - 1);
    }
}
