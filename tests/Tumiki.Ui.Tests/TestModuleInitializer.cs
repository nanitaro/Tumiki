// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Runtime.CompilerServices;
using Tumiki.Core.Localization;

namespace Tumiki.Ui.Tests;

static class TestModuleInitializer
{
    /// <summary>表示言語を日本語に決める (窓の文言を日本語で比べるテストがあるので、英語の OS で走らせても同じ結果にする)。</summary>
    [ModuleInitializer]
    internal static void Initialize() => UiLanguage.Apply(UiLanguage.Japanese);
}
