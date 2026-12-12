// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Text.Json;

namespace Tumiki.Plugins;

/// <summary>
/// 付属のノードごとの、利用者の使い方の記録: お気に入り、最近使った順。キーは、ノードの種類 ID。
/// プラグインの <see cref="PluginMetaStore"/> と同じ作りで、<c>&lt;exe&gt;\UserData\nodemeta.json</c> に置く (タグはない)。
/// </summary>
public sealed class NodeMetaStore
{
    /// <summary>覚えておく、最近使ったノードの数。</summary>
    public const int RecentCapacity = 12;

    sealed class Data
    {
        public List<string> Favorites { get; set; } = [];
        public List<string> Recent { get; set; } = [];
    }

    static readonly JsonSerializerOptions s_options = new() { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    readonly string _path;
    readonly object _lock = new();
    Data _data = new();

    /// <param name="path">保存先のファイル (例: <c>UserData\nodemeta.json</c>)。</param>
    public NodeMetaStore(string path)
    {
        _path = path;
        Load();
    }

    public bool IsFavorite(string typeId)
    {
        lock (_lock) return _data.Favorites.Contains(typeId, StringComparer.OrdinalIgnoreCase);
    }

    public void SetFavorite(string typeId, bool favorite)
    {
        lock (_lock)
        {
            _data.Favorites.RemoveAll(k => string.Equals(k, typeId, StringComparison.OrdinalIgnoreCase));
            if (favorite) _data.Favorites.Add(typeId);
            Save();
        }
    }

    /// <summary>最近使った順の番号 (0 がいちばん新しい)。使っていなければ -1。</summary>
    public int RecentRank(string typeId)
    {
        lock (_lock) return _data.Recent.FindIndex(k => string.Equals(k, typeId, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>使った (グラフに足した) ことを覚えて、最近使った順の先頭に置く。</summary>
    public void MarkUsed(string typeId)
    {
        lock (_lock)
        {
            _data.Recent.RemoveAll(k => string.Equals(k, typeId, StringComparison.OrdinalIgnoreCase));
            _data.Recent.Insert(0, typeId);
            if (_data.Recent.Count > RecentCapacity) _data.Recent.RemoveRange(RecentCapacity, _data.Recent.Count - RecentCapacity);
            Save();
        }
    }

    void Load()
    {
        try
        {
            var loaded = JsonSettingsFile.Read<Data>(_path, s_options);
            if (loaded == null) return;
            loaded.Favorites ??= [];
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
