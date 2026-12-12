// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

namespace Tumiki.Core.Project;

/// <summary>汎用エディタの窓の大きさ (利用者が変えたもの)。ノードごとに、プロジェクトに保存する。</summary>
public sealed class EditorWindowSize
{
    public double Width { get; set; }

    public double Height { get; set; }

    /// <summary>使える値か。ファイルは手で書き換えられるので、NaN・無限大・0 以下は捨てる。</summary>
    public bool IsValid => double.IsFinite(Width) && double.IsFinite(Height) && Width > 0 && Height > 0;
}
