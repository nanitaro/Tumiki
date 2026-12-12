// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using Tumiki.Audio.Nodes;
using Tumiki.Core.Plugins;
using Tumiki.Plugins.Resources;

namespace Tumiki.Plugins;

public enum QuickAddKind
{
    Node,
    Plugin,
}

/// <summary>検索して追加する欄の、候補 1 つ (付属のノード、またはスキャンで見つけたプラグイン)。</summary>
public sealed record QuickAddItem(QuickAddKind Kind, string Title, string Detail, string Tags, bool IsFavorite, int RecentRank, NodeTypeInfo? Node, PluginInfo? Plugin)
{
    /// <summary>画面に出す、候補の種類。</summary>
    public string KindLabel => (IsFavorite ? "★ " : "") + (Kind == QuickAddKind.Node ? Strings.QuickAdd_KindNode : Strings.QuickAdd_KindPlugin);
}

/// <summary>ノードとプラグインを、名前で探して追加する欄の、候補の作成と検索 (画面に依存しないので、テストできる)。</summary>
public static class QuickAddSearch
{
    /// <summary>画面に出す候補の数の上限 (プラグインが数千個あっても、欄を軽く保つ)。</summary>
    public const int MaxResults = 100;

    /// <param name="nodeMeta">ノードのお気に入りと最近使った順 (省略すると、ノードには付けない)。</param>
    public static IReadOnlyList<QuickAddItem> BuildItems(IEnumerable<NodeTypeInfo> nodeTypes, IEnumerable<PluginInfo> plugins, PluginMetaStore meta,
        NodeMetaStore? nodeMeta = null)
    {
        var items = new List<QuickAddItem>();
        foreach (var type in nodeTypes)
            // 別名は「タグ」の欄に入れる (画面には出さず、検索の対象にだけなる)
            items.Add(new QuickAddItem(QuickAddKind.Node, type.DisplayName, type.Category, type.Aliases,
                nodeMeta?.IsFavorite(type.TypeId) ?? false, nodeMeta?.RecentRank(type.TypeId) ?? -1, type, null));
        foreach (var plugin in plugins)
        {
            var tags = string.Join(' ', meta.TagsOf(plugin));
            items.Add(new QuickAddItem(QuickAddKind.Plugin, plugin.Name, $"{plugin.Format} · {plugin.Vendor} · {plugin.KindLabel} · {plugin.BitnessLabel}", tags,
                meta.IsFavorite(plugin), meta.RecentRank(plugin), null, plugin));
        }
        return items;
    }

    /// <summary>
    /// 空白で区切った言葉がすべて含まれる候補を、近い順に返す: 名前が言葉で始まるもの → 名前に含むもの → 詳細やタグに含むもの。
    /// 同じ近さなら、ノード → プラグイン (お気に入り、最近使った順) の順。言葉がなければ、その順で全部 (上限まで)。
    /// </summary>
    public static IReadOnlyList<QuickAddItem> Search(IReadOnlyList<QuickAddItem> items, string query, int max = MaxResults)
    {
        var tokens = PluginFilter.Tokens(query);
        var scored = new List<(QuickAddItem Item, int Score)>();
        foreach (var item in items)
        {
            if (!PluginFilter.MatchesAll(tokens, item.Title, item.Detail, item.Tags)) continue;
            scored.Add((item, tokens.Sum(token => TokenScore(item, token))));
        }
        var ordered = scored
            .OrderBy(s => s.Score)
            .ThenBy(s => s.Item.Kind)
            .ThenBy(s => s.Item.IsFavorite ? 0 : 1)
            .ThenBy(s => s.Item.RecentRank < 0 ? int.MaxValue : s.Item.RecentRank);
        // 言葉があるときは、同じ近さのものを名前順にする。ないときは、元の順 (ノードの一覧の順、プラグインのスキャンの順) のまま
        if (tokens.Length > 0) ordered = ordered.ThenBy(s => s.Item.Title, StringComparer.CurrentCultureIgnoreCase);
        return [.. ordered.Select(s => s.Item).Take(max)];
    }

    /// <summary>言葉 1 つの近さ (小さいほど近い)。</summary>
    static int TokenScore(QuickAddItem item, string token)
    {
        if (item.Title.StartsWith(token, StringComparison.CurrentCultureIgnoreCase)) return 0;
        if (item.Title.Contains(token, StringComparison.CurrentCultureIgnoreCase)) return 1;
        return 2;
    }
}
