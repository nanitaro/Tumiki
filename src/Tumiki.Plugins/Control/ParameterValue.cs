// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

namespace Tumiki.Plugins.Control;

/// <summary>パラメータ一覧の 1 行。Value は 0〜1 に正規化した値、Display はプラグインが表示する値の文字列、Steps は段の数 (連続なら 0)。</summary>
public sealed record ParameterValue(string Key, string Name, double Value, string Display, int Steps);
