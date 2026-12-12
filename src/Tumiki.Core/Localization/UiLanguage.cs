// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Globalization;
using System.Text.Json;

namespace Tumiki.Core.Localization;

/// <summary>利用者が選んだ表示言語。<see cref="Auto"/> は OS の表示言語に合わせる。</summary>
public enum UiLanguageSetting
{
    Auto,
    Japanese,
    English,
}

/// <summary>
/// 画面の表示言語 (日本語 / 英語)。選んだ値は <c>&lt;exe&gt;\UserData\language.json</c> に覚え、次の起動から効く (その場では替えない)。
/// 変えるのは <see cref="CultureInfo.CurrentUICulture"/> だけで、<see cref="CultureInfo.CurrentCulture"/> は変えない
/// (数値や日付の書式、保存するファイルの中身に影響させないため)。
/// </summary>
public static class UiLanguage
{
    /// <summary>
    /// 本体が決めた言語を、ブリッジ (Tumiki.PluginHost) へ渡す環境変数。
    /// x86 のブリッジは <c>PluginHost_x86\</c> にいて UserData の場所が違うので、設定のファイルは読ませない。
    /// </summary>
    public const string EnvironmentVariable = "TUMIKI_UI_CULTURE";

    public const string Japanese = "ja";
    public const string English = "en";

    static string s_settingsPath = Path.Combine(AppContext.BaseDirectory, "UserData", "language.json");

    /// <summary>テストのときに、設定のファイルを専用の場所に変える。</summary>
    public static void SetSettingsPath(string path) => s_settingsPath = path;

    /// <summary>保存してある選択を読む。ファイルがない・壊れているときは自動。</summary>
    public static UiLanguageSetting LoadSetting()
    {
        try
        {
            if (!File.Exists(s_settingsPath)) return UiLanguageSetting.Auto;
            using var document = JsonDocument.Parse(File.ReadAllText(s_settingsPath));
            return document.RootElement.TryGetProperty("language", out var value) && value.ValueKind == JsonValueKind.String
                ? Parse(value.GetString())
                : UiLanguageSetting.Auto;
        }
        catch
        {
            return UiLanguageSetting.Auto;
        }
    }

    public static void SaveSetting(UiLanguageSetting setting)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(s_settingsPath)!);
            File.WriteAllText(s_settingsPath, JsonSerializer.Serialize(new { language = ToText(setting) }));
        }
        catch
        {
            // 覚えられなくても、今の動作には影響しない
        }
    }

    /// <summary>選択と OS の表示言語から、使う言語 (<see cref="Japanese"/> / <see cref="English"/>) を決める。OS が日本語以外なら英語。</summary>
    public static string Resolve(UiLanguageSetting setting, CultureInfo osCulture) => setting switch
    {
        UiLanguageSetting.Japanese => Japanese,
        UiLanguageSetting.English => English,
        _ => osCulture.TwoLetterISOLanguageName == Japanese ? Japanese : English,
    };

    /// <summary>このプロセスの表示言語を決める (今のスレッドと、これから作るスレッドの両方)。知らない名前は何もしない。</summary>
    public static void Apply(string cultureName)
    {
        CultureInfo culture;
        try { culture = CultureInfo.GetCultureInfo(cultureName); }
        catch (CultureNotFoundException) { return; }
        CultureInfo.DefaultThreadCurrentUICulture = culture;
        CultureInfo.CurrentUICulture = culture;
    }

    /// <summary>起動のときに呼ぶ。保存してある選択と OS の表示言語から決めて、反映する。</summary>
    public static string ApplySaved()
    {
        // InstalledUICulture は OS の表示言語 (CurrentUICulture は、すでに誰かが変えているかもしれない)
        var name = Resolve(LoadSetting(), CultureInfo.InstalledUICulture);
        Apply(name);
        return name;
    }

    /// <summary>
    /// 表示言語に合う文書 (マニュアル、第三者の通知) のパス。日本語なら <paramref name="path"/> のまま、
    /// それ以外なら隣の英語版 (<c>名前.en.拡張子</c>)。英語版がなければ、読めないよりはよいので元のファイルにする。
    /// </summary>
    public static string LocalizedDocument(string path, CultureInfo culture)
    {
        if (culture.TwoLetterISOLanguageName == Japanese) return path;
        var english = Path.ChangeExtension(path, ".en" + Path.GetExtension(path));
        return File.Exists(english) ? english : path;
    }

    static UiLanguageSetting Parse(string? text) => text switch
    {
        "ja" => UiLanguageSetting.Japanese,
        "en" => UiLanguageSetting.English,
        _ => UiLanguageSetting.Auto,
    };

    static string ToText(UiLanguageSetting setting) => setting switch
    {
        UiLanguageSetting.Japanese => "ja",
        UiLanguageSetting.English => "en",
        _ => "auto",
    };
}
