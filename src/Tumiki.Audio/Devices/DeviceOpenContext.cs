// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using Tumiki.Core.Devices;

namespace Tumiki.Audio.Devices;

/// <summary>デバイスを開くときの共通の値。</summary>
internal sealed record DeviceOpenContext(int SampleRate, int BlockSize, int LatencyMilliseconds, AudioBitDepth BitDepth = AudioBitDepth.Auto,
    AudioDitherMode Dither = AudioDitherMode.Auto, bool MuteDitherOnSilence = false)
{
    public int LatencyFrames => SampleRate * LatencyMilliseconds / 1000;

    /// <summary>
    /// 許容する蓄積量に加え、WinMM が最大3バッファをまとめて受け渡す余地を確保する。
    /// 設定が500 msの場合も、1パケットとブロック端数だけで満杯にならないようにする。
    /// </summary>
    public int RingFrames => Math.Max(Math.Max(BlockSize * 8, SampleRate / 2), MaxLatencyFrames + LatencyFrames * 3);

    /// <summary>マスター以外のデバイスで許す遅延。これを超えたら古いデータを捨てる。</summary>
    public int MaxLatencyFrames => LatencyFrames * 2 + BlockSize * 2;
}
