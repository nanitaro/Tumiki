// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using Tumiki.Core.Devices;

namespace Tumiki.Core.Project;

/// <summary>
/// MIDI クロックの同期。送出は、トランスポートに合わせて、選んだ MIDI 出力へクロック (F8)・開始 (FA)・停止 (FC)・続き (FB)・
/// ソングポジション (F2) を送る。追従は、選んだ MIDI 入力のクロックに、テンポ・再生・位置を合わせる。
/// </summary>
public sealed class SyncSettings
{
    public List<MidiDeviceRef> ClockOutputs { get; set; } = [];

    /// <summary>途中の位置から再生するときや、止めて位置を変えたときに、ソングポジションを送る。</summary>
    public bool SendSongPosition { get; set; } = true;

    /// <summary>止まっている間もクロックを送る (テンポを合わせ続ける機器のため)。</summary>
    public bool ClockWhileStopped { get; set; }

    /// <summary>追従する MIDI 入力。null なら追従しない。</summary>
    public MidiDeviceRef? ClockInput { get; set; }

    /// <summary>追従するとき、開始・停止・続き (FA / FC / FB) でトランスポートを動かす。</summary>
    public bool FollowStartStop { get; set; } = true;
}
