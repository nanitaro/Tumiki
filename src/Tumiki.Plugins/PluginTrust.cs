// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Collections.Frozen;
using System.Text.Json;
using System.Text.Json.Nodes;
using Tumiki.Core.Plugins;

namespace Tumiki.Plugins;

/// <summary>
/// 読み込んでよいプラグインの判定。プロジェクトのファイルには、プラグインの DLL のパスがそのまま書かれているので、
/// 他人から受け取ったファイルを開くと、書かれた場所 (ネットワークの共有やダウンロードフォルダ) の DLL を読み込んで、
/// 中のコードが利用者の権限で動いてしまう。そこで、スキャンで見つけたもの (利用者が入れたもの) と、利用者が設定欄で許可したものだけを読み込む。
/// 判定はパスの文字列だけで行い、ファイルには触らない (ネットワークのパスに、接続しに行かないため)。
/// 許可したものは <c>&lt;exe&gt;\UserData\plugintrust.json</c> に覚える。作りは <see cref="PluginBlockStore"/> と同じ。
/// </summary>
public sealed class PluginTrust
{
    sealed class Data
    {
        public List<string> Allowed { get; set; } = [];
    }

    static readonly JsonSerializerOptions s_options = new() { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    readonly string? _path;
    readonly bool _allowAll;
    readonly object _lock = new();
    Data _data = new();
    // スキャンで見つけたもの。読み込みのスレッドからも読むので、作り直した集合ごと差し替える
    FrozenSet<string> _known = FrozenSet<string>.Empty;

    /// <param name="path">許可したものの保存先 (例: <c>UserData\plugintrust.json</c>)。</param>
    public PluginTrust(string path)
    {
        _path = path;
        Load();
    }

    PluginTrust()
    {
        _allowAll = true;
    }

    /// <summary>すべてを読み込んでよいとする判定 (テスト用。実際のプラグインのパスを直接使うテストのため)。</summary>
    public static PluginTrust AllowAll() => new();

    /// <summary>スキャンで見つけたプラグインの一覧を入れ直す (起動時のキャッシュと、スキャンし直したあと)。</summary>
    public void SetKnown(IEnumerable<PluginInfo> plugins) =>
        Volatile.Write(ref _known, plugins.Select(p => KnownKey(p.Format, p.Path, p.ClassId)).ToFrozenSet(StringComparer.OrdinalIgnoreCase));

    /// <summary>このノードの設定のプラグインを、読み込んでよいか。</summary>
    public bool IsTrusted(string format, JsonObject settings)
    {
        if (_allowAll) return true;
        var path = settings["path"]?.GetValue<string>() ?? "";
        var classId = settings["classId"]?.GetValue<string>() ?? "";
        if (Volatile.Read(ref _known).Contains(KnownKey(format, path, classId))) return true;
        var key = PluginNodes.KeyOf(format, settings);
        lock (_lock) return _data.Allowed.Contains(key, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>利用者が許可したものとして覚える (<see cref="PluginNodes.KeyOf"/> のキー)。</summary>
    public void Allow(string key)
    {
        if (_allowAll) return;
        lock (_lock)
        {
            if (_data.Allowed.Contains(key, StringComparer.OrdinalIgnoreCase)) return;
            _data.Allowed.Add(key);
            Save();
        }
    }

    /// <summary>
    /// スキャンの結果と比べるキー。DX は、DLL を直接使えないとき、登録から CLSID で作る (登録済みのどの COM でも作れてしまう) ので、CLSID まで比べる。
    /// ほかの形式は、ファイルが決まれば中身は利用者が入れたものなので、ファイルだけで比べる (保存したときとクラス ID の書き方が違っても、止めないように)。
    /// </summary>
    static string KnownKey(string format, string path, string classId) =>
        format == "DX" ? $"{format}|{path}|{classId}" : $"{format}|{path}";

    void Load()
    {
        try
        {
            if (_path == null || !File.Exists(_path)) return;
            var loaded = JsonSerializer.Deserialize<Data>(File.ReadAllText(_path), s_options);
            if (loaded == null) return;
            loaded.Allowed ??= [];
            _data = loaded;
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            // 壊れていたら、空から始める (許可が外れるだけで、もう一度許可すれば読み込める)
        }
    }

    void Save()
    {
        if (_path == null) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(_path))!);
            var temp = _path + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(_data, s_options));
            File.Move(temp, _path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 保存できなくても、今回の起動中は許可したまま
        }
    }
}
