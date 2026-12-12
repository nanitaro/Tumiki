// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Globalization;
using Tumiki.Plugins.Resources;

namespace Tumiki.Plugins;

/// <summary>
/// エディタ窓の表示スケールの選び方。プラグインによって、DPI の扱いがまちまちなので、利用者が選べるようにする。
/// 値は文字列で、設定ファイルやブリッジとのやり取りにもそのまま使う。
/// <list type="bullet">
/// <item><c>auto</c>: 画面の倍率をプラグインに伝える (既定)。</item>
/// <item><c>1.00</c> など: その倍率をプラグインに伝える (VST3、CLAP、LV2 のみ。VST2 には伝える口がない)。</item>
/// <item><c>system</c>: エディタを DPI 非対応の窓として作り、Windows に拡大させる (DPI 非対応の古いプラグイン向け。少しぼやける)。</item>
/// </list>
/// </summary>
public static class EditorScale
{
    public const string Auto = "auto";
    public const string System = "system";

    /// <summary>固定の倍率の候補。</summary>
    public static readonly float[] FixedScales = [1.00f, 1.25f, 1.50f, 1.75f, 2.00f];

    /// <summary>知らない値・空は、自動にする。</summary>
    public static string Normalize(string? mode)
    {
        if (string.Equals(mode, System, StringComparison.OrdinalIgnoreCase)) return System;
        return TryGetFixed(mode, out var value) ? FromFixed(value) : Auto;
    }

    public static string FromFixed(float scale) => scale.ToString("0.00", CultureInfo.InvariantCulture);

    /// <summary>固定の倍率の値ならその倍率を返す (候補にない値は受け付けない)。</summary>
    public static bool TryGetFixed(string? mode, out float scale)
    {
        scale = 0;
        if (!float.TryParse(mode, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed)) return false;
        foreach (var candidate in FixedScales)
        {
            if (Math.Abs(candidate - parsed) < 0.001f)
            {
                scale = candidate;
                return true;
            }
        }
        return false;
    }

    /// <summary>倍率をプラグインに伝えられる形式か (VST3 の IPlugViewContentScaleSupport、CLAP の gui.set_scale、LV2 の ui:scaleFactor。VST2 と DirectX のプロパティページには伝える口がない)。</summary>
    public static bool CanSendScale(string format) => format is "VST3" or "CLAP" or "LV2";

    /// <param name="canSendScale">倍率をプラグインに伝えられるか (<see cref="CanSendScale"/>)。</param>
    public static string Label(string mode, bool canSendScale = true) =>
        mode == Auto ? (canSendScale ? Strings.EditorScale_AutoSendScale : Strings.EditorScale_AutoPlugin)
        : mode == System ? Strings.EditorScale_System
        : TryGetFixed(mode, out var scale) ? string.Format(Strings.EditorScale_Fixed, (int)Math.Round(scale * 100))
        : mode;
}

