// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Text.Json;
using Tumiki.Core.Plugins;

namespace Tumiki.Plugins;

/// <summary>
/// プラグインごとの、利用者が付けた情報: お気に入り、タグ、最近使った順。
/// プラグインの一覧 (スキャンの結果のキャッシュ) とは別に、<c>&lt;exe&gt;\UserData\pluginmeta.json</c> に置く (スキャンし直しても消えないように)。
/// </summary>
public sealed class PluginMetaStore
{
    /// <summary>覚えておく、最近使ったプラグインの数。</summary>
    public const int RecentCapacity = 20;

    const int MaxTags = 10;
    const int MaxTagLength = 24;

    sealed class Data
    {
        public List<string> Favorites { get; set; } = [];
        public Dictionary<string, List<string>> Tags { get; set; } = [];
        public List<string> Recent { get; set; } = [];
    }

    static readonly JsonSerializerOptions s_options = new() { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    readonly string _path;
    readonly object _lock = new();
    Data _data = new();

    /// <param name="path">保存先のファイル (例: <c>UserData\pluginmeta.json</c>)。</param>
    public PluginMetaStore(string path)
    {
        _path = path;
        Load();
    }

    /// <summary>プラグインを見分けるキー (形式、ファイル、クラス)。</summary>
    public static string KeyOf(PluginInfo plugin) => $"{plugin.Format}|{plugin.Path}|{plugin.ClassId}";

    public bool IsFavorite(PluginInfo plugin)
    {
        lock (_lock) return _data.Favorites.Contains(KeyOf(plugin), StringComparer.OrdinalIgnoreCase);
    }

    public void SetFavorite(PluginInfo plugin, bool favorite)
    {
        var key = KeyOf(plugin);
        lock (_lock)
        {
            _data.Favorites.RemoveAll(k => string.Equals(k, key, StringComparison.OrdinalIgnoreCase));
            if (favorite) _data.Favorites.Add(key);
            Save();
        }
    }

    public IReadOnlyList<string> TagsOf(PluginInfo plugin)
    {
        lock (_lock) return _data.Tags.TryGetValue(KeyOf(plugin), out var tags) ? [.. tags] : [];
    }

    /// <summary>タグを置き換える (整える: 空や重複を除き、長さと数を制限する)。空にすると、そのプラグインのタグは消える。</summary>
    public void SetTags(PluginInfo plugin, IEnumerable<string> tags)
    {
        var cleaned = Clean(tags);
        var key = KeyOf(plugin);
        lock (_lock)
        {
            if (cleaned.Count == 0) _data.Tags.Remove(key);
            else _data.Tags[key] = cleaned;
            Save();
        }
    }

    /// <summary>使われているタグの一覧 (重複なし、五十音・アルファベット順)。</summary>
    public IReadOnlyList<string> AllTags()
    {
        lock (_lock)
            return [.. _data.Tags.Values.SelectMany(t => t).Distinct(StringComparer.CurrentCultureIgnoreCase).Order(StringComparer.CurrentCultureIgnoreCase)];
    }

    /// <summary>最近使った順の番号 (0 がいちばん新しい)。使っていなければ -1。</summary>
    public int RecentRank(PluginInfo plugin)
    {
        var key = KeyOf(plugin);
        lock (_lock) return _data.Recent.FindIndex(k => string.Equals(k, key, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>使った (グラフに足した) ことを覚えて、最近使った順の先頭に置く。</summary>
    public void MarkUsed(PluginInfo plugin)
    {
        var key = KeyOf(plugin);
        lock (_lock)
        {
            _data.Recent.RemoveAll(k => string.Equals(k, key, StringComparison.OrdinalIgnoreCase));
            _data.Recent.Insert(0, key);
            if (_data.Recent.Count > RecentCapacity) _data.Recent.RemoveRange(RecentCapacity, _data.Recent.Count - RecentCapacity);
            Save();
        }
    }

    /// <summary>入力欄の文字 (カンマで区切る) から、タグの一覧を作る。</summary>
    public static IReadOnlyList<string> ParseTags(string text) =>
        Clean(text.Split([',', '、', '，'], StringSplitOptions.RemoveEmptyEntries));

    /// <summary>タグを入力欄に出すときの文字。</summary>
    public static string FormatTags(IEnumerable<string> tags) => string.Join(", ", tags);

    static List<string> Clean(IEnumerable<string> tags) =>
    [
        .. tags.Select(t => t.Trim())
            .Where(t => t.Length > 0)
            .Select(t => t.Length > MaxTagLength ? t[..MaxTagLength] : t)
            .Distinct(StringComparer.CurrentCultureIgnoreCase)
            .Take(MaxTags),
    ];

    void Load()
    {
        try
        {
            var loaded = JsonSettingsFile.Read<Data>(_path, s_options);
            if (loaded == null) return;
            loaded.Favorites ??= [];
            loaded.Tags ??= [];
            loaded.Recent ??= [];
            _data = loaded;
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            // 壊れていたら、空から始める (一覧が使えなくなるよりよい)
        }
    }

    void Save()
    {
        try
        {
            // 一時ファイルから置き換える保存方法を保つ。
            JsonSettingsFile.Write(_path, _data, s_options, replaceAtomically: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 保存できなくても、今の表示には影響させない
        }
    }
}
