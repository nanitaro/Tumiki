// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Security.Cryptography;
using System.Text.Json;

namespace Tumiki.Audio.Session;

/// <summary>信頼したプロジェクトのファイル 1 件 (フルパスと、そのときの中身の SHA-256)。</summary>
public sealed record TrustedProject(string Path, string Sha256);

/// <summary>
/// 開くときの確認 (<see cref="ProjectOpenCheck"/>) を出さなくてよいプロジェクトのファイル (<c>&lt;exe&gt;\UserData\trustedprojects.json</c>)。
/// 自分で保存したファイルと、確認の窓で「そのまま開く」を選んだファイルを、パスと中身のハッシュで覚える。
/// 中身が変われば (他人が書き換えた、同じ名前の別のファイルで上書きした)、また尋ねる。作りは PluginBlockStore と同じ。
/// </summary>
public sealed class TrustedProjectStore
{
    sealed class Data
    {
        public List<TrustedProject> Files { get; set; } = [];
    }

    /// <summary>覚えておく数の上限 (古いものから忘れる)。</summary>
    public const int MaxEntries = 500;

    static readonly JsonSerializerOptions s_options = new() { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    readonly string _path;
    readonly object _lock = new();
    Data _data = new();

    /// <param name="path">保存先のファイル (例: <c>UserData\trustedprojects.json</c>)。</param>
    public TrustedProjectStore(string path)
    {
        _path = path;
        Load();
    }

    /// <summary>ファイルの中身のハッシュ (16 進数の文字列)。</summary>
    public static string Hash(ReadOnlySpan<byte> content) => Convert.ToHexString(SHA256.HashData(content));

    public bool IsTrusted(string path, string sha256)
    {
        var full = System.IO.Path.GetFullPath(path);
        lock (_lock)
            return _data.Files.Any(f => string.Equals(f.Path, full, StringComparison.OrdinalIgnoreCase) && string.Equals(f.Sha256, sha256, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>信頼したものとして覚える (同じパスの古い記録は置き換える)。</summary>
    public void Trust(string path, string sha256)
    {
        var full = System.IO.Path.GetFullPath(path);
        lock (_lock)
        {
            _data.Files.RemoveAll(f => string.Equals(f.Path, full, StringComparison.OrdinalIgnoreCase));
            _data.Files.Add(new TrustedProject(full, sha256));
            if (_data.Files.Count > MaxEntries) _data.Files.RemoveRange(0, _data.Files.Count - MaxEntries);
            Save();
        }
    }

    void Load()
    {
        try
        {
            if (!File.Exists(_path)) return;
            var loaded = JsonSerializer.Deserialize<Data>(File.ReadAllText(_path), s_options);
            if (loaded == null) return;
            loaded.Files = [.. (loaded.Files ?? []).Where(f => f?.Path != null && f.Sha256 != null)];
            _data = loaded;
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            // 壊れていたら、空から始める (確認の窓が、もう一度出るだけ)
        }
    }

    void Save()
    {
        try
        {
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(_path))!);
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
