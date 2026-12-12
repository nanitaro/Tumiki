// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Globalization;
using Tumiki.Audio.Resources;

namespace Tumiki.Audio.Nodes;

/// <summary>
/// 検索の別名に足す、日本語と英語の両方の名前。英語の画面でも日本語の名前で、日本語の画面でも英語の名前で見つかるようにする。
/// <see cref="NodeRegistry"/> と <see cref="EffectCatalog"/> の静的な表の初期化から呼ぶので、状態を持たない別のクラスにしている
/// (どちらかに置くと、初期化の順番によっては、作りかけの表を読む)。
/// </summary>
internal static class SearchNames
{
    static readonly CultureInfo Japanese = CultureInfo.GetCultureInfo("ja");
    static readonly CultureInfo English = CultureInfo.GetCultureInfo("en");

    /// <summary>表のキーの、日本語と英語の名前 (空白で区切る)。</summary>
    public static string Of(params string[] keys) =>
        string.Join(' ', keys.SelectMany(k => new[] { Strings.ResourceManager.GetString(k, Japanese), Strings.ResourceManager.GetString(k, English) }));
}
