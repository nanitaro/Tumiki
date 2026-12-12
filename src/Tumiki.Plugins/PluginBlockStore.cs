// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Text.Json;

namespace Tumiki.Plugins;

/// <summary>読み込まないプラグイン 1 件。Key は「形式|ファイル|クラス ID」 (<see cref="PluginMetaStore.KeyOf"/> と同じ)。</summary>
public sealed record BlockedPlugin(string Key, string Name, DateTime BlockedAt);

/// <summary>
/// 読み込み中にアプリごと落ちたプラグインの記録 (<c>&lt;exe&gt;\UserData\pluginblock.json</c>)。ここにあるプラグインは、次回から読み込まない。
/// 解除するまで残る。作りは <see cref="NodeMetaStore"/> と同じ (一時ファイルに書いてから置き換える、壊れていたら空から始める)。
/// </summary>
public sealed class PluginBlockStore
{
    sealed class Data
    {
        public List<BlockedPlugin> Blocked { get; set; } = [];
    }

    static readonly JsonSerializerOptions s_options = new() { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    readonly string _path;
    readonly object _lock = new();
    Data _data = new();

    /// <param name="path">保存先のファイル (例: <c>UserData\pluginblock.json</c>)。</param>
    public PluginBlockStore(string path)
    {
        _path = path;
        Load();
    }

    /// <summary>読み込まないプラグインの一覧 (ブロックした順)。</summary>
    public IReadOnlyList<BlockedPlugin> All
    {
        get
        {
            lock (_lock) return [.. _data.Blocked];
        }
    }

    public bool IsBlocked(string key)
    {
        lock (_lock) return _data.Blocked.Any(b => string.Equals(b.Key, key, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>読み込まないプラグインに足す。すでにあれば何もしない。</summary>
    public void Block(string key, string name)
    {
        lock (_lock)
        {
            if (_data.Blocked.Any(b => string.Equals(b.Key, key, StringComparison.OrdinalIgnoreCase))) return;
            _data.Blocked.Add(new BlockedPlugin(key, name, DateTime.Now));
            Save();
        }
    }

    /// <summary>解除する。あったら true。</summary>
    public bool Unblock(string key)
    {
        lock (_lock)
        {
            var removed = _data.Blocked.RemoveAll(b => string.Equals(b.Key, key, StringComparison.OrdinalIgnoreCase)) > 0;
            if (removed) Save();
            return removed;
        }
    }

    void Load()
    {
        try
        {
            if (!File.Exists(_path)) return;
            var loaded = JsonSerializer.Deserialize<Data>(File.ReadAllText(_path), s_options);
            if (loaded == null) return;
            loaded.Blocked ??= [];
            _data = loaded;
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            // 壊れていたら、空から始める (読み込めなくなるより、ブロックが外れるほうがよい)
        }
    }

    void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(_path))!);
            var temp = _path + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(_data, s_options));
            File.Move(temp, _path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 保存できなくても、今の動きには影響させない
        }
    }
}
