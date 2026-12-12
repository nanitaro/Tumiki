// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using Tumiki.Clap;

namespace Tumiki.Plugins;

/// <summary>
/// CLAP のプリセットの一覧を、ノードの「プログラム」(番号と名前) として扱うための写し。作ったあとは変えない (差し替える)。
/// 同じ名前のプリセットが並ぶと選択欄で見分けられないので、2 つ目からではなく、同じ名前のすべてに、ファイル名 (なければ load_key) を添える。
/// </summary>
public sealed class ClapPresetList
{
    public static ClapPresetList Empty { get; } = new([]);

    public ClapPresetList(IReadOnlyList<ClapPreset> presets)
    {
        Presets = presets;
        var names = presets.Select(p => p.Name).ToArray();
        var duplicated = names.GroupBy(n => n, StringComparer.CurrentCultureIgnoreCase).Where(g => g.Count() > 1).Select(g => g.Key)
            .ToHashSet(StringComparer.CurrentCultureIgnoreCase);
        for (int i = 0; i < names.Length; i++)
        {
            if (!duplicated.Contains(names[i])) continue;
            var p = presets[i];
            var hint = p.Location != null ? Path.GetFileNameWithoutExtension(p.Location) : p.LoadKey;
            if (!string.IsNullOrEmpty(hint) && !string.Equals(hint, p.Name, StringComparison.CurrentCultureIgnoreCase)) names[i] = $"{p.Name} ({hint})";
        }
        // 添えても同じものが残ったら、番号で見分ける
        var seen = new Dictionary<string, int>(StringComparer.CurrentCultureIgnoreCase);
        for (int i = 0; i < names.Length; i++)
        {
            var count = seen.TryGetValue(names[i], out var c) ? c + 1 : 1;
            seen[names[i]] = count;
            if (count > 1) names[i] = $"{names[i]} ({count})";
        }
        Names = names;
    }

    public IReadOnlyList<ClapPreset> Presets { get; }

    /// <summary>選択欄に出す名前 (Presets と同じ順)。</summary>
    public IReadOnlyList<string> Names { get; }

    public int Count => Presets.Count;

    /// <summary>preset-load の loaded で知らされたプリセットの番号。一覧になければ -1。</summary>
    public int IndexOf(uint kind, string? location, string? loadKey)
    {
        for (int i = 0; i < Presets.Count; i++)
            if (Presets[i].Matches(kind, location, loadKey)) return i;
        return -1;
    }
}
