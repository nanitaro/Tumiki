// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using Tumiki.Core.Graph;

namespace Tumiki.Core.Project;

/// <summary>パッチ 1 つ分 (グラフ全体)。</summary>
public sealed class PatchDocument
{
    public string Name { get; set; } = "";

    /// <summary>曲ごとのメモ (セットリストの画面に出す)。項目がない古いファイルは空。</summary>
    public string Note { get; set; } = "";

    public List<NodeDocument> Nodes { get; set; } = [];

    public List<ConnectionModel> Connections { get; set; } = [];
}
