// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Text.Json;

namespace Tumiki.Core.Project;

/// <summary>
/// 最近使ったプロジェクトファイルの一覧と、起動時に前回のプロジェクトを開くかの設定。
/// 置き場所は、ほかの設定と同じ <c>&lt;exe&gt;\UserData\recent.json</c> (呼び出し側がパスを渡す)。
/// </summary>
public sealed class RecentFiles
{
    /// <summary>覚えておくファイルの数。</summary>
    public const int Capacity = 10;

    static readonly JsonSerializerOptions s_options = new() { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    /// <summary>新しい順。</summary>
    public List<string> Files { get; set; } = [];

    /// <summary>起動したときに、いちばん新しいファイルを開く。</summary>
    public bool OpenLastOnStartup { get; set; }

    /// <summary>開いたり保存したりしたファイルを先頭に置く (同じファイルは、大文字と小文字を区別せずに 1 つにする)。</summary>
    public void Add(string path)
    {
        var full = Path.GetFullPath(path);
        Files.RemoveAll(f => string.Equals(f, full, StringComparison.OrdinalIgnoreCase));
        Files.Insert(0, full);
        if (Files.Count > Capacity) Files.RemoveRange(Capacity, Files.Count - Capacity);
    }

    public void Remove(string path) => Files.RemoveAll(f => string.Equals(f, path, StringComparison.OrdinalIgnoreCase));

    /// <summary>読み込む。ファイルがないか、壊れていれば、空の一覧にする (起動を止めないため)。</summary>
    public static RecentFiles Load(string path)
    {
        try
        {
            if (!File.Exists(path)) return new();
            var loaded = JsonSerializer.Deserialize<RecentFiles>(File.ReadAllText(path), s_options) ?? new();
            loaded.Files = [.. loaded.Files.Where(f => !string.IsNullOrWhiteSpace(f)).Take(Capacity)];
            return loaded;
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            return new();
        }
    }

    public void Save(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        File.WriteAllText(path, JsonSerializer.Serialize(this, s_options));
    }
}
