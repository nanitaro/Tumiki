// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using Tumiki.Core.Devices;
using Tumiki.Dither;
using Tumiki.Audio.Resources;

namespace Tumiki.Audio.Devices;

/// <summary>
/// ディザの方式の名前と、ノイズシェーピングの係数。画面の選択欄と、PcmOutputConverter の表示で同じ名前を使う。
/// </summary>
public static class DitherCatalog
{
    /// <summary>選択欄に出す順番。Auto は古いファイルのためのもので、TPDF と同じなので出さない。</summary>
    public static IReadOnlyList<AudioDitherMode> Selectable { get; } =
    [
        AudioDitherMode.None,
        AudioDitherMode.Tpdf,
        AudioDitherMode.TpdfHighPass,
        AudioDitherMode.Rpdf,
        AudioDitherMode.Gaussian,
        AudioDitherMode.ShapedFirstOrder,
        AudioDitherMode.Lipshitz,
        AudioDitherMode.FWeighted,
        AudioDitherMode.ModifiedEWeighted,
        AudioDitherMode.ImprovedEWeighted,
        AudioDitherMode.Shibata,
        AudioDitherMode.ShibataLow,
        AudioDitherMode.ShibataHigh,
    ];

    public static string Name(AudioDitherMode mode) => mode switch
    {
        AudioDitherMode.None => Strings.Dither_None,
        AudioDitherMode.Auto or AudioDitherMode.Tpdf => "TPDF",
        AudioDitherMode.TpdfHighPass => Strings.Dither_TpdfHighPass,
        AudioDitherMode.Rpdf => "RPDF",
        AudioDitherMode.Gaussian => Strings.Dither_Gaussian,
        AudioDitherMode.ShapedFirstOrder => Strings.Dither_ShapedFirstOrder,
        AudioDitherMode.Lipshitz => Strings.Dither_Lipshitz,
        AudioDitherMode.FWeighted => Strings.Dither_FWeighted,
        AudioDitherMode.ModifiedEWeighted => Strings.Dither_ModifiedEWeighted,
        AudioDitherMode.ImprovedEWeighted => Strings.Dither_ImprovedEWeighted,
        AudioDitherMode.Shibata => Strings.Dither_Shibata,
        AudioDitherMode.ShibataLow => Strings.Dither_ShibataLow,
        AudioDitherMode.ShibataHigh => Strings.Dither_ShibataHigh,
        _ => throw new ArgumentOutOfRangeException(nameof(mode)),
    };

    /// <summary>選択欄の表示。係数がサンプルレートで決まる方式には、使えるレートを書き添える。</summary>
    public static string Label(AudioDitherMode mode) => mode switch
    {
        AudioDitherMode.Lipshitz or AudioDitherMode.ShibataHigh => $"{Name(mode)} (44.1 kHz)",
        AudioDitherMode.FWeighted or AudioDitherMode.ModifiedEWeighted or AudioDitherMode.ImprovedEWeighted
            or AudioDitherMode.ShibataLow => $"{Name(mode)} (44.1 / 48 kHz)",
        AudioDitherMode.Shibata => $"{Name(mode)} (8〜48 kHz)",
        _ => Name(mode),
    };

    /// <summary>誤差を戻すフィルタを使う方式か (係数がないレートでは TPDF になる)。</summary>
    public static bool IsShaped(AudioDitherMode mode) => mode >= AudioDitherMode.ShapedFirstOrder;

    /// <summary>このレートで、指定した方式がそのまま使えるか。</summary>
    public static bool IsAvailable(AudioDitherMode mode, int sampleRate) => !IsShaped(mode) || Coefficients(mode, sampleRate) != null;

    /// <summary>
    /// ノイズシェーピングの係数 (h[0] が 1 つ前の誤差)。量子化する値は x − Σ h[k]·e[n−1−k]。
    /// このレートで使える係数がなければ null。
    /// </summary>
    internal static double[]? Coefficients(AudioDitherMode mode, int sampleRate)
    {
        // 1 次はレートによらず安定する (雑音は (1 − z⁻¹) の形で高域へ寄る)。
        if (mode == AudioDitherMode.ShapedFirstOrder) return s_firstOrder;
        // ほかの係数は SoX 由来 (LGPL) なので、別の DLL (Tumiki.Dither) に置いている。
        return SoxName(mode) is { } name ? SoxDitherFilters.Coefficients(name, sampleRate) : null;
    }

    static string? SoxName(AudioDitherMode mode) => mode switch
    {
        AudioDitherMode.Lipshitz => SoxDitherFilters.Lipshitz,
        AudioDitherMode.FWeighted => SoxDitherFilters.FWeighted,
        AudioDitherMode.ModifiedEWeighted => SoxDitherFilters.ModifiedEWeighted,
        AudioDitherMode.ImprovedEWeighted => SoxDitherFilters.ImprovedEWeighted,
        AudioDitherMode.Shibata => SoxDitherFilters.Shibata,
        AudioDitherMode.ShibataLow => SoxDitherFilters.ShibataLow,
        AudioDitherMode.ShibataHigh => SoxDitherFilters.ShibataHigh,
        _ => null,
    };

    static readonly double[] s_firstOrder = [1.0];
}
