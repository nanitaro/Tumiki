// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using Tumiki.Core.Devices;

namespace Tumiki.Core.Project;

/// <summary>パッチを切り替える MIDI。Channel は 1〜16、0 はすべて。プログラムチェンジ N で N 番目 (0 から) のパッチになる。</summary>
public sealed class PatchSwitchSettings
{
    public bool Enabled { get; set; }

    public MidiDeviceRef? Device { get; set; }

    public int Channel { get; set; }

    /// <summary>
    /// パッチを切り替えるとき、出力をフェードアウト / フェードインする長さ (ミリ秒。エンジンが動いているときだけ)。0 でフェードなし。
    /// 項目がない古いファイルは、既定の 30 ms。
    /// </summary>
    public int FadeMs { get; set; } = 30;

    /// <summary>
    /// 「次のパッチ / 前のパッチ」が、最後や最初に来たとき、反対の端へ回るか。false (既定) なら、そこで止まる
    /// (ライブ中に、意図せず最初の曲へ戻らないように)。
    /// </summary>
    public bool WrapAround { get; set; }
}
