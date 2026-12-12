// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

namespace Tumiki.Plugins;

/// <summary>スキャンとブリッジで共通のホスト配置。x64 は本体直下、x86 は専用フォルダ。</summary>
internal static class PluginHostPaths
{
    public static string Executable(int bitness, string? baseDirectory = null)
    {
        var directory = baseDirectory ?? AppContext.BaseDirectory;
        if (bitness == 32) directory = Path.Combine(directory, "PluginHost_x86");
        return Path.Combine(directory, "Tumiki.PluginHost.exe");
    }
}
