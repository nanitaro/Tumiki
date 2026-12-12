// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

namespace Tumiki.Plugins.Scanning;

/// <summary>
/// プラグインの検索フォルダの設定 (UserData\searchpaths.json)。
/// ExtraPaths はユーザーが足したフォルダ (VST3、VST2、CLAP、LV2 のすべてを探す)、DisabledPaths は外したフォルダ (既定のものも、追加したものも)。
/// </summary>
public sealed record PluginSearchSettings(List<string> ExtraPaths, List<string> DisabledPaths);
