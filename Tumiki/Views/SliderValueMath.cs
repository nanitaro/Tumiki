// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

namespace Tumiki.Views;

/// <summary>操作した値を、0 を基準とする刻みに揃える。読み込み時には使わない。</summary>
internal static class SliderValueMath
{
    public static double Snap(double value, double step, double minimum, double maximum)
    {
        if (value <= minimum) return minimum;
        if (value >= maximum) return maximum;
        return Math.Clamp(Math.Round(Math.Round(value / step, MidpointRounding.AwayFromZero) * step, 10), minimum, maximum);
    }

    public static double Next(double value, double step, double minimum, double maximum, int direction)
    {
        var tick = direction > 0 ? Math.Floor(value / step + 1e-9) + 1 : Math.Ceiling(value / step - 1e-9) - 1;
        return Math.Clamp(Math.Round(tick * step, 10), minimum, maximum);
    }
}
