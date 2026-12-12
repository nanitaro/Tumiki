// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using Tumiki.Core.Graph;

namespace Tumiki.Audio.Session;

/// <summary>
/// ノードを別のものに差し替えるとき、古いノードのポートを、新しいノードのどのポートへつなぎ直すかを決める (画面に依存しないので、テストできる)。
/// まず、(種類・向き・名前) が同じものを対応づける。残ったものは、(種類・向き) が同じ中での順番で対応づける。
/// 対応が付かなかった古いポートは、null (つなぎ直せない)。新しいポートは、1 つの古いポートにしか対応しない。
/// </summary>
public static class PortMapper
{
    /// <returns>古いポートの ID → 新しいポートの ID (対応がなければ null)。</returns>
    public static IReadOnlyDictionary<string, string?> Map(IReadOnlyList<PortInfo> oldPorts, IReadOnlyList<PortInfo> newPorts)
    {
        var map = new Dictionary<string, string?>();
        var taken = new HashSet<string>();

        // 1. 種類・向き・名前が同じもの
        foreach (var old in oldPorts)
        {
            var same = newPorts.FirstOrDefault(p => !taken.Contains(p.Id) && p.Kind == old.Kind && p.Direction == old.Direction && p.Name == old.Name);
            map[old.Id] = same?.Id;
            if (same != null) taken.Add(same.Id);
        }

        // 2. 残ったものは、種類・向きが同じ中での順番で
        foreach (var group in oldPorts.Where(p => map[p.Id] == null).GroupBy(p => (p.Kind, p.Direction)))
        {
            var candidates = newPorts.Where(p => !taken.Contains(p.Id) && (p.Kind, p.Direction) == group.Key).ToList();
            var index = 0;
            foreach (var old in group)
            {
                if (index >= candidates.Count) break;
                map[old.Id] = candidates[index].Id;
                taken.Add(candidates[index].Id);
                index++;
            }
        }
        return map;
    }
}
