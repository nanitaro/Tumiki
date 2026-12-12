// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

namespace Tumiki.ViewModels;

/// <summary>つまみを動かしている最中に、読み直しで上書きしない間 (ミリ秒)。</summary>
internal static class PerformanceEditGuard
{
    public const long HoldMilliseconds = 600;

    /// <summary>まだ操作していない印。long.MinValue だと、引き算で桁があふれて、いつも「操作中」と判定されるので、十分に昔の時刻にする。</summary>
    public const long Never = -1_000_000_000_000;

    public static long Now => Environment.TickCount64;
}
