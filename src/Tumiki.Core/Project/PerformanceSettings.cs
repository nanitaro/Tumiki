// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

namespace Tumiki.Core.Project;

/// <summary>パフォーマンス画面の区画の種類 (保存ファイルには、この文字が入る。新しい種類を足しても、古い版は、読み飛ばせる)。</summary>
public static class PerformanceTileKinds
{
    public const string LevelMeter = "level";
    public const string Loudness = "loudness";
    public const string Gain = "gain";
    public const string Parameter = "parameter";
    public const string Mute = "mute";
    public const string Bypass = "bypass";
    public const string Editor = "editor";

    public static readonly IReadOnlyList<string> All = [LevelMeter, Loudness, Gain, Parameter, Mute, Bypass, Editor];

    public static bool IsKnown(string? kind) => kind != null && All.Contains(kind);
}

/// <summary>パフォーマンス画面の区画 1 つ。ノードは ID で指す (パッチを切り替えても、同じ ID のノードは使い回されるので、そのまま効く)。</summary>
public sealed class PerformanceTile
{
    public Guid Id { get; set; } = Guid.NewGuid();

    /// <summary><see cref="PerformanceTileKinds"/> のどれか。知らない文字 (新しい版で作ったもの) は、画面で飛ばすが、ファイルには残す。</summary>
    public string Kind { get; set; } = PerformanceTileKinds.LevelMeter;

    public Guid NodeId { get; set; }

    /// <summary>パラメータの区画で、どのつまみか (プラグインは GetParameterValues の Key、エフェクトはつまみの名前)。</summary>
    public string? ParameterKey { get; set; }

    /// <summary>区画の題名。空なら、ノードの名前などから作る。</summary>
    public string? Title { get; set; }

    /// <summary>幅 (列の数。1〜3)。</summary>
    public int Span { get; set; } = 1;
}

/// <summary>パフォーマンス画面の設定 (区画の並び)。</summary>
public sealed class PerformanceSettings
{
    public List<PerformanceTile> Tiles { get; set; } = [];
}
