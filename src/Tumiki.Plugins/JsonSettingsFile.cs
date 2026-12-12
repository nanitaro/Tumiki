// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Text.Json;

namespace Tumiki.Plugins;

/// <summary>設定の JSON 入出力。既定値への復帰や例外の扱いは、設定の種類ごとに呼び出し側で決める。</summary>
internal static class JsonSettingsFile
{
    static readonly JsonSerializerOptions s_indented = new() { WriteIndented = true };

    public static T? Read<T>(string path, JsonSerializerOptions? options = null) =>
        File.Exists(path) ? JsonSerializer.Deserialize<T>(File.ReadAllText(path), options) : default;

    public static void Write<T>(string path, T value, JsonSerializerOptions? options = null, bool replaceAtomically = false)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(replaceAtomically ? Path.GetFullPath(path) : path)!);
        var destination = replaceAtomically ? path + ".tmp" : path;
        File.WriteAllText(destination, JsonSerializer.Serialize(value, options ?? s_indented));
        if (replaceAtomically) File.Move(destination, path, overwrite: true);
    }
}
