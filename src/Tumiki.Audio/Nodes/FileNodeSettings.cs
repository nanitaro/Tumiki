// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Text.Json.Nodes;
using Tumiki.Audio.Session;
using Tumiki.Audio.Resources;

namespace Tumiki.Audio.Nodes;

static class FileNodeSettings
{
    public static string GetString(JsonObject s, string key) => s[key]?.GetValue<string>() ?? "";

    public static bool GetBool(JsonObject s, string key, bool defaultValue) => s[key]?.GetValue<bool>() ?? defaultValue;

    /// <summary>
    /// 読み書きするファイル。「安全に開く」でネットワークのパスに印を付けたノードは、空 (ファイルなし) として扱う
    /// (開いただけで、ネットワークの共有へ接続しに行かないように)。設定欄でファイルを選び直すと、印が消えて使われる。
    /// URL は、印がなくても (信頼したファイルでも、設定欄で打っても) 読まない。
    /// </summary>
    public static string GetPath(JsonObject s) => IsPathBlocked(s) ? "" : GetString(s, "path");

    public static bool IsPathBlocked(JsonObject s) =>
        s[ProjectOpenCheck.PathBlockedKey]?.GetValue<bool>() == true || ProjectOpenCheck.IsUrl(GetString(s, "path"));

    /// <summary>読んでいないとき (<see cref="IsPathBlocked"/>) の、状態欄の文言。</summary>
    public static string BlockedMessage(JsonObject s) => ProjectOpenCheck.IsUrl(GetString(s, "path"))
        ? Strings.File_UrlNotAllowed
        : Strings.File_NetworkBlocked;

    /// <summary>読んでいないときはその文言、読むときは null。</summary>
    public static string? BlockedReason(JsonObject s) => IsPathBlocked(s) ? BlockedMessage(s) : null;
}
