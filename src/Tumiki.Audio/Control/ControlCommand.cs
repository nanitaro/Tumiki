// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using Tumiki.Core.Project;

namespace Tumiki.Audio.Control;

/// <summary>
/// 外部操作 (MIDI の割り当て、OSC) から決まった、1 つの操作。ノードは、ID か名前で指す (名前は、空白を「_」に読み替えて比べる)。
/// </summary>
/// <param name="Value">
/// ミュート・バイパス: −1 = 切り替え、0 = 切る、1 = 入れる。ゲイン: dB。テンポ: BPM。パッチ: 番号 (0 から)。ほかは使わない。
/// </param>
public sealed record ControlCommand(ControlKind Kind, string? NodeName = null, Guid? NodeId = null, double Value = 0)
{
    /// <summary>ミュート・バイパスの「切り替え」。</summary>
    public const double Toggle = -1;
}
