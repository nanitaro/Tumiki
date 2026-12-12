// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Tumiki.Core.Localization;
using Tumiki.Plugins;

namespace Tumiki.Tests;

/// <summary>
/// 表示言語 (日本語 / 英語) の見張り。
/// 文言の表 (Resources\Strings.resx = 日本語、Strings.en.resx = 英語) は、ソースの .resx を直接読んで比べる (アプリの表は、このテストから参照できないため)。
/// 表示言語はプロセス全体の設定なので、ここでは英語に切り替えない (並んで動くほかのテストが日本語の文言を比べている)。英語の文言は、言語を指定して引く。
/// </summary>
public partial class LocalizationTests : IDisposable
{
    static readonly CultureInfo English = CultureInfo.GetCultureInfo("en");

    readonly string _root = Path.Combine(AppContext.BaseDirectory, "LocalizationTests", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        UiLanguage.SetSettingsPath(Path.Combine(AppContext.BaseDirectory, "UserData", "language.json"));
        try { Directory.Delete(_root, recursive: true); } catch (DirectoryNotFoundException) { }
    }

    static string RepositoryRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "Tumiki.slnx"))) return dir.FullName;
        throw new InvalidOperationException("リポジトリの場所 (Tumiki.slnx) が見つかりません");
    }

    /// <summary>文言の表 (日本語) の一覧。アプリとライブラリのすべて。</summary>
    public static TheoryData<string> NeutralTables()
    {
        var root = RepositoryRoot();
        var data = new TheoryData<string>();
        foreach (var top in new[] { "Tumiki", "src" })
            foreach (var path in Directory.EnumerateFiles(Path.Combine(root, top), "Strings.resx", SearchOption.AllDirectories))
                if (!path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") && !path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"))
                    data.Add(Path.GetRelativePath(root, path));
        return data;
    }

    static Dictionary<string, string> ReadTable(string path) =>
        XDocument.Load(path).Root!.Elements("data")
            .ToDictionary(e => (string)e.Attribute("name")!, e => (string?)e.Element("value") ?? "");

    [GeneratedRegex(@"\{(\d+)(?:[,:][^}]*)?\}")]
    private static partial Regex Placeholder();

    static string[] Placeholders(string text) => [.. Placeholder().Matches(text).Select(m => m.Groups[1].Value).Distinct().Order()];

    [Fact]
    public void 文言の表が少なくとも本体_プラグイン_エディタ窓の3つある()
    {
        var tables = NeutralTables().Select(row => row.Data).ToArray();
        Assert.Contains(Path.Combine("Tumiki", "Resources", "Strings.resx"), tables);
        Assert.Contains(Path.Combine("src", "Tumiki.Plugins", "Resources", "Strings.resx"), tables);
        Assert.Contains(Path.Combine("src", "Tumiki.PluginUi", "Resources", "Strings.resx"), tables);
        Assert.Contains(Path.Combine("src", "Tumiki.Audio", "Resources", "Strings.resx"), tables);
        Assert.Contains(Path.Combine("src", "Tumiki.Core", "Resources", "Strings.resx"), tables);
    }

    [GeneratedRegex(@"[\p{IsHiragana}\p{IsKatakana}\p{IsCJKUnifiedIdeographs}]")]
    private static partial Regex Japanese();

    [GeneratedRegex("<!--.*?-->", RegexOptions.Singleline)]
    private static partial Regex XmlComment();

    /// <summary>アプリの XAML の全部 (主画面と、Views の窓・ダイアログ)。</summary>
    public static TheoryData<string> AppXamlFiles()
    {
        var root = RepositoryRoot();
        var data = new TheoryData<string>();
        foreach (var path in Directory.EnumerateFiles(Path.Combine(root, "Tumiki"), "*.xaml", SearchOption.AllDirectories))
            if (!path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") && !path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"))
                data.Add(Path.GetRelativePath(root, path));
        return data;
    }

    [Theory]
    [MemberData(nameof(AppXamlFiles))]
    public void XAMLに日本語の直書きが残っていない(string xaml)
    {
        // 文言は Resources\Strings.resx に置き、x:Static で引く (英語の画面で、日本語が混ざらないように)。
        // 言語のメニューの「日本語」だけは、読めない言語の画面からでも戻せるよう、わざと訳さない
        var text = XmlComment().Replace(File.ReadAllText(Path.Combine(RepositoryRoot(), xaml)), "")
            .Replace("Header=\"日本語 (_J)\"", "");
        var lines = text.Split('\n').Where(line => Japanese().IsMatch(line)).Select(line => line.Trim()).ToArray();
        Assert.True(lines.Length == 0, "日本語の直書き:\n" + string.Join("\n", lines));
    }

    [Fact]
    public void XAMLの見張りは_主画面とViewsの窓を対象にする()
    {
        var files = AppXamlFiles().Select(row => row.Data).ToArray();
        Assert.Contains(Path.Combine("Tumiki", "MainWindow.xaml"), files);
        Assert.Contains(Path.Combine("Tumiki", "Views", "SetlistWindow.xaml"), files);
        Assert.Contains(Path.Combine("Tumiki", "Views", "PerformanceWindow.xaml"), files);
    }

    [Fact]
    public void 一覧のノードは_日本語の名前でも英語の名前でも検索で見つかる()
    {
        // 表示言語は切り替えられないので、表から両方の言語の名前を引いて探す
        var palette = Tumiki.Audio.Nodes.NodeRegistry.Types.Where(t => t.InPalette).ToList();
        Directory.CreateDirectory(_root);
        var meta = new NodeMetaStore(Path.Combine(_root, "nodemeta.json"));
        var manager = Tumiki.Audio.Resources.Strings.ResourceManager;
        var japanese = CultureInfo.GetCultureInfo("ja");
        var keys = manager.GetResourceSet(English, true, false)!.Cast<System.Collections.DictionaryEntry>()
            .Select(e => (string)e.Key).Where(k => (k.StartsWith("Node_") || k.StartsWith("Effect_")) && k != "Node_Subgraph").ToArray();
        Assert.Equal(palette.Count, keys.Length);
        foreach (var key in keys)
        {
            var ja = manager.GetString(key, japanese)!;
            var en = manager.GetString(key, English)!;
            Assert.Contains(palette, t => t.DisplayName == ja);   // テストは日本語で動くので、表示名は日本語
            foreach (var query in new[] { ja, en })
                Assert.True(NodeFilter.Apply(palette, null, LibraryView.All, meta, query).Any(t => t.DisplayName == ja), $"「{query}」で {ja} が見つからない");
        }
    }

    [Theory]
    [MemberData(nameof(NeutralTables))]
    public void 日本語の表のキーは英語の表にすべてあり_空でなく_差し込みの番号が同じ(string table)
    {
        var neutralPath = Path.Combine(RepositoryRoot(), table);
        var englishPath = Path.ChangeExtension(neutralPath, ".en.resx");
        Assert.True(File.Exists(englishPath), $"英語の表がありません: {englishPath}");

        var neutral = ReadTable(neutralPath);
        var english = ReadTable(englishPath);
        Assert.Empty(neutral.Keys.Except(english.Keys));   // 英語が足りない
        Assert.Empty(english.Keys.Except(neutral.Keys));   // 日本語の表から消したキーが、英語に残っている
        foreach (var (key, value) in neutral)
        {
            Assert.False(string.IsNullOrWhiteSpace(value), $"日本語が空です: {key}");
            Assert.False(string.IsNullOrWhiteSpace(english[key]), $"英語が空です: {key}");
            Assert.True(Placeholders(value).SequenceEqual(Placeholders(english[key])), $"差し込みの番号が違います: {key}");
        }
    }

    [Fact]
    public void 英語のサテライトから英語の文言を引ける_日本語は中立の表()
    {
        var manager = Tumiki.Plugins.Resources.Strings.ResourceManager;
        Assert.Equal("Send {0}%", manager.GetString("EditorScale_Fixed", English));
        Assert.Equal("{0}% を伝える", manager.GetString("EditorScale_Fixed", CultureInfo.GetCultureInfo("ja-JP")));
        // 英語以外の知らない言語は、中立 (日本語) に落ちる
        Assert.Equal("{0}% を伝える", manager.GetString("EditorScale_Fixed", CultureInfo.GetCultureInfo("de-DE")));
    }

    [Fact]
    public void テストは日本語で動く()
    {
        // TestModuleInitializer が日本語にしている (英語の OS で走らせても、日本語の文言を比べるテストが通るように)
        Assert.Equal("ja", CultureInfo.CurrentUICulture.TwoLetterISOLanguageName);
        Assert.Equal("150% を伝える", EditorScale.Label("1.50"));
    }

    [Fact]
    public void x86のブリッジにも英語のサテライトが入る()
    {
        var hostDir = Path.GetDirectoryName(PluginHostPaths.Executable(32))!;
        Assert.True(File.Exists(Path.Combine(hostDir, "en", "Tumiki.PluginUi.resources.dll")), "x86 のブリッジにエディタ窓の英語の表がありません");
        Assert.True(File.Exists(Path.Combine(hostDir, "en", "Tumiki.Plugins.resources.dll")), "x86 のブリッジにプラグインの英語の表がありません");
    }

    [Theory]
    [InlineData(UiLanguageSetting.Auto, "ja-JP", "ja")]
    [InlineData(UiLanguageSetting.Auto, "ja", "ja")]
    [InlineData(UiLanguageSetting.Auto, "en-US", "en")]
    [InlineData(UiLanguageSetting.Auto, "de-DE", "en")]
    [InlineData(UiLanguageSetting.Japanese, "en-US", "ja")]
    [InlineData(UiLanguageSetting.English, "ja-JP", "en")]
    public void 表示言語は_自動ならOSが日本語のときだけ日本語(UiLanguageSetting setting, string os, string expected)
    {
        Assert.Equal(expected, UiLanguage.Resolve(setting, CultureInfo.GetCultureInfo(os)));
    }

    [Fact]
    public void 選んだ言語を覚えて読み直せる_ないときと壊れたときは自動()
    {
        var path = Path.Combine(_root, "language.json");
        UiLanguage.SetSettingsPath(path);
        Assert.Equal(UiLanguageSetting.Auto, UiLanguage.LoadSetting());

        UiLanguage.SaveSetting(UiLanguageSetting.English);
        Assert.Equal(UiLanguageSetting.English, UiLanguage.LoadSetting());
        UiLanguage.SaveSetting(UiLanguageSetting.Japanese);
        Assert.Equal(UiLanguageSetting.Japanese, UiLanguage.LoadSetting());
        UiLanguage.SaveSetting(UiLanguageSetting.Auto);
        Assert.Equal(UiLanguageSetting.Auto, UiLanguage.LoadSetting());

        File.WriteAllText(path, "{ 壊れた");
        Assert.Equal(UiLanguageSetting.Auto, UiLanguage.LoadSetting());
        File.WriteAllText(path, """{"language":"fr"}""");
        Assert.Equal(UiLanguageSetting.Auto, UiLanguage.LoadSetting());
    }

    // ---- 文書 (マニュアル、README、第三者の通知) の英語版。日本語版を直して英語版を忘れたときに気づくための見張り

    static string ReadDocument(string relative) => File.ReadAllText(Path.Combine(RepositoryRoot(), relative));

    [GeneratedRegex("\\sid=\"([^\"]+)\"")]
    private static partial Regex HtmlId();

    [GeneratedRegex("\\s(?:href|src)=\"([^\"]+)\"")]
    private static partial Regex HtmlReference();

    [GeneratedRegex(@"\]\(([^)\s]+)\)")]
    private static partial Regex MarkdownLink();

    [GeneratedRegex(@"licenses/[A-Za-z0-9_.-]*[A-Za-z0-9_-]")]
    private static partial Regex LicenseFile();

    static string[] Captures(Regex regex, string text) => [.. regex.Matches(text).Select(m => m.Groups[1].Value)];

    [Fact]
    public void マニュアルの英語版は_日本語版と同じ章と図を持つ()
    {
        var ja = ReadDocument("manual/index.html");
        var en = ReadDocument("manual/index.en.html");
        Assert.Contains("<html lang=\"en\"", en);
        Assert.Equal(Captures(HtmlId(), ja), Captures(HtmlId(), en));

        // 図は、同じ名前の英語版 (images/en/) を、同じ順番で使う
        static string[] Images(string html) => [.. Captures(HtmlReference(), html).Where(r => r.StartsWith("assets/images/"))];
        Assert.NotEmpty(Images(ja));
        Assert.Equal(Images(ja).Select(i => i.Replace("assets/images/", "assets/images/en/")), Images(en));
    }

    [Theory]
    [InlineData("index.html")]
    [InlineData("index.en.html")]
    public void マニュアルの参照先がすべてある(string page)
    {
        var folder = Path.Combine(RepositoryRoot(), "manual");
        var html = File.ReadAllText(Path.Combine(folder, page));
        var ids = Captures(HtmlId(), html).ToHashSet();
        foreach (var reference in Captures(HtmlReference(), html))
        {
            if (reference.StartsWith("https://")) continue;
            if (reference.StartsWith('#')) Assert.True(ids.Contains(reference[1..]), $"ページ内のリンク先がありません: {reference}");
            else Assert.True(File.Exists(Path.Combine(folder, reference)), $"ファイルがありません: {reference}");
        }
    }

    [Fact]
    public void 英語の文書に日本語が残っていない()
    {
        // 言語を選ぶリンクと、実際のメニューの名前だけは、わざと日本語を残している
        var root = RepositoryRoot();
        var files = new List<string> { "README.en.md", "THIRD-PARTY-NOTICES.en.txt", "licenses/README-source.en.md", "manual/index.en.html" };
        files.AddRange(Directory.EnumerateFiles(Path.Combine(root, "manual", "assets", "images", "en"), "*.svg").Select(path => Path.GetRelativePath(root, path)));
        foreach (var file in files)
        {
            var text = ReadDocument(file)
                .Replace("[日本語](", "").Replace(">日本語</a>", "").Replace("Language / 言語", "");
            var lines = text.Split('\n').Where(line => Japanese().IsMatch(line)).Select(line => line.Trim()).ToArray();
            Assert.True(lines.Length == 0, $"{file} に日本語:\n" + string.Join("\n", lines));
        }
    }

    [Theory]
    [InlineData("README.md")]
    [InlineData("README.en.md")]
    [InlineData("licenses/README-source.md")]
    [InlineData("licenses/README-source.en.md")]
    public void READMEのリンク先のファイルがある(string file)
    {
        var folder = Path.GetDirectoryName(Path.Combine(RepositoryRoot(), file))!;
        foreach (var link in Captures(MarkdownLink(), ReadDocument(file)).Where(l => !l.StartsWith("http") && !l.StartsWith('#')))
            Assert.True(Path.Exists(Path.Combine(folder, link.Split('#')[0])), $"{file} のリンク先がありません: {link}");
    }

    [Fact]
    public void 第三者の通知の英語版は_日本語版と同じ部品と文書を挙げる()
    {
        var ja = ReadDocument("THIRD-PARTY-NOTICES.txt");
        var en = ReadDocument("THIRD-PARTY-NOTICES.en.txt");

        // バージョンの画面は、2 個以上の空白で 3 列に分けて読む。文書の列は、行ごとに同じでなければならない
        static string[][] Rows(string text, string header) =>
            [.. text.ReplaceLineEndings("\n").Split('\n').SkipWhile(l => !l.StartsWith(header)).Skip(1).TakeWhile(l => l.Trim().Length > 0)
                .Select(l => Regex.Split(l.Trim(), " {2,}"))];
        var jaRows = Rows(ja, "コンポーネント");
        var enRows = Rows(en, "Component ");
        Assert.NotEmpty(jaRows);
        Assert.All(jaRows.Concat(enRows), row => Assert.Equal(3, row.Length));
        Assert.Equal(jaRows.Select(r => r[2]), enRows.Select(r => r[2]));

        static string[] Files(string text) => [.. LicenseFile().Matches(text).Select(m => m.Value).Distinct().Order(StringComparer.Ordinal)];
        Assert.Equal(Files(ja.Replace("README-source.md", "README-source.en.md")), Files(en));
        Assert.All(Files(ja).Concat(Files(en)), file => Assert.True(File.Exists(Path.Combine(RepositoryRoot(), file)), $"ファイルがありません: {file}"));
    }

    [Fact]
    public void 文書は_日本語なら元のファイル_それ以外は英語版_英語版がなければ元のファイル()
    {
        Directory.CreateDirectory(_root);
        var page = Path.Combine(_root, "index.html");
        var english = Path.Combine(_root, "index.en.html");
        File.WriteAllText(page, "");
        Assert.Equal(page, UiLanguage.LocalizedDocument(page, English));

        File.WriteAllText(english, "");
        Assert.Equal(english, UiLanguage.LocalizedDocument(page, English));
        Assert.Equal(english, UiLanguage.LocalizedDocument(page, CultureInfo.GetCultureInfo("en-US")));
        Assert.Equal(page, UiLanguage.LocalizedDocument(page, CultureInfo.GetCultureInfo("ja-JP")));
    }
}
