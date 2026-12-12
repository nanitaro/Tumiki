// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

namespace Tumiki.Core.Graph;

/// <summary>ノードの動かし方。</summary>
public enum NodeMode
{
    /// <summary>ふつうに処理する。</summary>
    Normal,

    /// <summary>処理せず、入力をそのまま出力へ渡す (遅延補償の遅れは保つ)。</summary>
    Bypass,

    /// <summary>処理せず、何も出さない。</summary>
    Mute,
}
