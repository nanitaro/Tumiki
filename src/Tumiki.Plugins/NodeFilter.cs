// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using Tumiki.Audio.Nodes;

namespace Tumiki.Plugins;

/// <summary>ノード一覧の絞り込み (画面に依存しないので、テストできる)。</summary>
public static class NodeFilter
{
    /// <summary>
    /// 検索の文字 (空白で区切った言葉が、すべて、名前・分類・別名のどれかに含まれるもの)、分類 (null は、絞り込まない)、
    /// 表示 (すべて / お気に入り / 最近使った) で絞る。「最近使った」は、新しい順に並べる。
    /// </summary>
    public static IReadOnlyList<NodeTypeInfo> Apply(IEnumerable<NodeTypeInfo> types, string? category, LibraryView view, NodeMetaStore meta, string text = "")
    {
        var tokens = PluginFilter.Tokens(text);
        var result = new List<NodeTypeInfo>();
        foreach (var type in types)
        {
            if (category != null && !string.Equals(type.Category, category, StringComparison.CurrentCultureIgnoreCase)) continue;
            if (view == LibraryView.Favorites && !meta.IsFavorite(type.TypeId)) continue;
            if (view == LibraryView.Recent && meta.RecentRank(type.TypeId) < 0) continue;
            if (!PluginFilter.MatchesAll(tokens, type.DisplayName, type.Category, type.Aliases)) continue;
            result.Add(type);
        }
        return view == LibraryView.Recent ? [.. result.OrderBy(t => meta.RecentRank(t.TypeId))] : result;
    }

    /// <summary>分類の一覧 (一覧に出てくる順。重複なし)。</summary>
    public static IReadOnlyList<string> Categories(IEnumerable<NodeTypeInfo> types) =>
        [.. types.Select(t => t.Category).Distinct(StringComparer.CurrentCultureIgnoreCase)];
}
