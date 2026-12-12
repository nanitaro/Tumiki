// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using Tumiki.Core.Plugins;

namespace Tumiki.Plugins;

/// <summary>プラグイン一覧とノード一覧の、表示の切り替え。</summary>
public enum LibraryView
{
    All,
    Favorites,

    /// <summary>最近使ったものだけを、新しい順に出す。</summary>
    Recent,
}

/// <summary>プラグイン一覧の絞り込みの条件 (null は、絞り込まない)。</summary>
public sealed record PluginFilterCriteria(
    string Text = "", PluginKind? Kind = null, string? Format = null, string? Vendor = null, string? Tag = null, LibraryView View = LibraryView.All);

/// <summary>プラグイン一覧の絞り込み (画面に依存しないので、テストできる)。</summary>
public static class PluginFilter
{
    public static IReadOnlyList<PluginInfo> Apply(IEnumerable<PluginInfo> all, PluginFilterCriteria criteria, PluginMetaStore meta)
    {
        var tokens = Tokens(criteria.Text);
        var result = new List<PluginInfo>();
        foreach (var p in all)
        {
            if (criteria.Kind != null && p.Kind != criteria.Kind) continue;
            if (criteria.Format != null && p.Format != criteria.Format) continue;
            if (criteria.Vendor != null && !string.Equals(p.Vendor, criteria.Vendor, StringComparison.CurrentCultureIgnoreCase)) continue;
            if (criteria.View == LibraryView.Favorites && !meta.IsFavorite(p)) continue;
            if (criteria.View == LibraryView.Recent && meta.RecentRank(p) < 0) continue;
            var tags = meta.TagsOf(p);
            if (criteria.Tag != null && !tags.Contains(criteria.Tag, StringComparer.CurrentCultureIgnoreCase)) continue;
            if (!MatchesAll(tokens, p.Name, p.Vendor, string.Join(' ', tags))) continue;
            result.Add(p);
        }
        // 最近使った順の表示は、新しい順に並べる。ほかは、スキャンの順のまま
        return criteria.View == LibraryView.Recent ? [.. result.OrderBy(meta.RecentRank)] : result;
    }

    /// <summary>開発元の一覧 (空を除く。重複なし、並べ替え済み)。</summary>
    public static IReadOnlyList<string> Vendors(IEnumerable<PluginInfo> all) =>
        [.. all.Select(p => p.Vendor.Trim()).Where(v => v.Length > 0).Distinct(StringComparer.CurrentCultureIgnoreCase).Order(StringComparer.CurrentCultureIgnoreCase)];

    /// <summary>空白で区切った言葉に分ける。</summary>
    public static string[] Tokens(string text) => text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);

    /// <summary>すべての言葉が、どれかの文字列に含まれているか (大文字と小文字を区別しない)。</summary>
    public static bool MatchesAll(string[] tokens, params string[] haystacks) =>
        tokens.All(token => haystacks.Any(h => h.Contains(token, StringComparison.CurrentCultureIgnoreCase)));
}
