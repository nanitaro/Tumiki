// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Runtime.CompilerServices;
using Tumiki.Core.Localization;
using Tumiki.Plugins;

namespace Tumiki.Tests;

static class TestModuleInitializer
{
    /// <summary>
    /// テストは、実際のプラグインのパスを直接ノードの設定に書くので、スキャンの結果がなくても読み込めるようにする。
    /// 読み込んでよいかの判定そのものは、PluginTrustTests が専用の判定に差し替えて確かめる。
    /// 表示言語は日本語に決める (日本語の文言を比べるテストが多いので、英語の OS で走らせても同じ結果にする)。
    /// </summary>
    [ModuleInitializer]
    internal static void Initialize()
    {
        PluginNodes.Trust = PluginTrust.AllowAll();
        UiLanguage.Apply(UiLanguage.Japanese);
    }
}
