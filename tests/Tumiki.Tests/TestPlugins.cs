// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Text.Json;
using Tumiki.Plugins.Scanning;

namespace Tumiki.Tests;

/// <summary>
/// 実際のプラグインを使うテストが、プラグインの置き場所を引くところ。
/// 置き場所は人によって違い、手元のフォルダの構成をソースに残したくないので、git の管理外の
/// <c>tests/test-plugins.jsonc</c> に書く (書き方は、git で管理するテンプレート <c>tests/test-plugins.template.jsonc</c>)。
/// 環境変数 <c>TUMIKI_TEST_PLUGINS</c> に絶対パスを入れると、そちらを読む。
/// ファイルも項目もなければ、そのプラグインを使うテストは飛ばす (失敗にはしない)。
/// </summary>
static class TestPlugins
{
    public const string FileName = "test-plugins.jsonc";
    public const string EnvironmentVariable = "TUMIKI_TEST_PLUGINS";

    // ファイルは出力へコピーせず、リポジトリから直接読む (書き直しても、ビルドし直さずに効くように)。
    static readonly Lazy<(string? File, Dictionary<string, string> Paths)> Table = new(Load);

    /// <summary>
    /// key のプラグインの置き場所。設定のファイル・項目・プラグインのどれかが無ければ、テストを飛ばす。
    /// </summary>
    public static string Path(string key)
    {
        var (file, paths) = Table.Value;
        if (file == null)
            Assert.Skip($"{FileName} がありません (tests\\test-plugins.template.jsonc を写して作り、{key} の置き場所を書いてください)");
        if (!paths.TryGetValue(key, out var path) || string.IsNullOrWhiteSpace(path))
            Assert.Skip($"{file} に {key} の置き場所が書かれていません");
        if (!File.Exists(path) && !Directory.Exists(path))
            Assert.Skip($"{key} がありません: {path}");
        return path;
    }

    /// <summary>key のプラグインがあれば置き場所、なければ null (テストを飛ばさずに、あるときだけ確かめる所用)。</summary>
    public static string? Find(string key) =>
        Table.Value.Paths.TryGetValue(key, out var path) && !string.IsNullOrWhiteSpace(path) && (File.Exists(path) || Directory.Exists(path))
            ? path
            : null;

    /// <summary>
    /// スキャンのテスト用: プラグインを既定の検索フォルダの外に置いた人でも見つかるよう、置き場所のフォルダを検索フォルダに足す。
    /// 既定のフォルダ (とその下) にあるときは足さない (同じプラグインを二重に見つけないため)。
    /// </summary>
    public static void AddSearchFolder(PluginScanService service, string pluginPath)
    {
        var folder = System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(pluginPath))!;
        var defaults = service.DefaultVst3SearchPaths().Concat(service.DefaultVst2SearchPaths())
            .Concat(service.DefaultClapSearchPaths()).Concat(service.DefaultLv2SearchPaths());
        if (defaults.Any(d => IsSameOrUnder(folder, d))) return;
        if (!service.ExtraSearchPaths.Contains(folder, StringComparer.OrdinalIgnoreCase)) service.ExtraSearchPaths.Add(folder);
    }

    static bool IsSameOrUnder(string folder, string root)
    {
        var a = System.IO.Path.TrimEndingDirectorySeparator(System.IO.Path.GetFullPath(folder));
        var b = System.IO.Path.TrimEndingDirectorySeparator(System.IO.Path.GetFullPath(root));
        return a.Equals(b, StringComparison.OrdinalIgnoreCase) || a.StartsWith(b + System.IO.Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }

    static (string? File, Dictionary<string, string> Paths) Load()
    {
        var file = Locate();
        var paths = new Dictionary<string, string>(StringComparer.Ordinal);
        if (file == null) return (null, paths);

        var options = new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };
        using var document = JsonDocument.Parse(File.ReadAllText(file), options);
        foreach (var entry in document.RootElement.EnumerateObject())
        {
            // 項目は { "name": ..., "path": ... }。path がない項目 (書きかけ) は、無いものとして扱う。
            if (entry.Value.ValueKind == JsonValueKind.Object && entry.Value.TryGetProperty("path", out var path) && path.ValueKind == JsonValueKind.String)
                paths[entry.Name] = Environment.ExpandEnvironmentVariables(path.GetString()!);
        }
        return (file, paths);
    }

    static string? Locate()
    {
        var fromEnvironment = Environment.GetEnvironmentVariable(EnvironmentVariable);
        if (!string.IsNullOrWhiteSpace(fromEnvironment))
            return File.Exists(fromEnvironment) ? fromEnvironment : null;

        // テストの出力先 (tests\Tumiki.Tests\bin\...) から親へたどって、リポジトリの tests フォルダを探す
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
        {
            if (!File.Exists(System.IO.Path.Combine(dir.FullName, "Tumiki.slnx"))) continue;
            var file = System.IO.Path.Combine(dir.FullName, "tests", FileName);
            return File.Exists(file) ? file : null;
        }
        return null;
    }
}
