// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

namespace Tumiki.Core.Project;

/// <summary>パフォーマンス画面の区画の並びを変える、純粋な関数 (画面にもセッションにも依存しないので、テストできる)。</summary>
public static class PerformanceLayout
{
    public const int MinSpan = 1;
    public const int MaxSpan = 3;

    public static int ClampSpan(int span) => Math.Clamp(span, MinSpan, MaxSpan);

    /// <summary>区画を末尾に足す。幅は範囲に収める。</summary>
    public static void Add(List<PerformanceTile> tiles, PerformanceTile tile)
    {
        tile.Span = ClampSpan(tile.Span);
        tiles.Add(tile);
    }

    /// <summary>区画を消す。なければ false。</summary>
    public static bool Remove(List<PerformanceTile> tiles, Guid id) => tiles.RemoveAll(t => t.Id == id) > 0;

    /// <summary>from 番目の区画を to 番目へ動かす。範囲の外・同じ位置は何もしない (false)。</summary>
    public static bool Move(List<PerformanceTile> tiles, int from, int to)
    {
        if (from < 0 || from >= tiles.Count || to < 0 || to >= tiles.Count || from == to) return false;
        var tile = tiles[from];
        tiles.RemoveAt(from);
        tiles.Insert(to, tile);
        return true;
    }

    /// <summary>区画の幅を変える。区画がなければ false。</summary>
    public static bool SetSpan(List<PerformanceTile> tiles, Guid id, int span)
    {
        var tile = tiles.FirstOrDefault(t => t.Id == id);
        if (tile == null) return false;
        tile.Span = ClampSpan(span);
        return true;
    }
}