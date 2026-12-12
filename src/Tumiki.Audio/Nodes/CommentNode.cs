// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Text.Json.Nodes;
using Tumiki.Audio.Engine;
using Tumiki.Core.Graph;

namespace Tumiki.Audio.Nodes;

/// <summary>
/// コメント / 枠。配線の意味を書き残す、見た目だけのノード。ポートも処理もない (音にも MIDI にも触らない)。
/// 画面では、大きさを変えられる枠として出し、枠を動かすと、中のノードも一緒に動く。
/// 設定: <c>note</c> (文)、<c>width</c> / <c>height</c> (枠の大きさ)、<c>color</c> (<see cref="Colors"/> のどれか)。
/// </summary>
public sealed class CommentNode : IAudioNode
{
    public const string TypeId = "util.comment";

    /// <summary>枠の色の名前 (設定 <c>color</c>)。先頭が既定。</summary>
    public static IReadOnlyList<string> Colors { get; } = ["blue", "green", "yellow", "red", "gray"];

    public const double DefaultWidth = 320, DefaultHeight = 200;

    /// <summary>枠の大きさの下限 (小さくしすぎて、つかめなくなるのを防ぐ)。</summary>
    public const double MinWidth = 80, MinHeight = 60;

    public CommentNode(JsonObject settings)
    {
    }

    public IReadOnlyList<PortInfo> Ports { get; } = [];

    /// <summary>入出力がないので、バイパスにはできない。</summary>
    public bool SupportsBypass => false;

    public void Prepare(EngineFormat format) { }

    public void Process(ProcessContext context) { }

    public bool TryApplySettings(JsonObject settings) => true;

    public void Dispose() { }

    /// <summary>設定から、枠の大きさを読む (ない・おかしい値は既定、下限未満は下限)。</summary>
    public static (double Width, double Height) SizeOf(JsonObject settings) =>
        (Math.Max(MinWidth, ReadNumber(settings, "width", DefaultWidth)), Math.Max(MinHeight, ReadNumber(settings, "height", DefaultHeight)));

    /// <summary>設定から、色の名前を読む (知らない名前は既定)。</summary>
    public static string ColorOf(JsonObject settings) =>
        settings["color"] is JsonValue v && v.TryGetValue<string>(out var name) && Colors.Contains(name) ? name : Colors[0];

    public static string NoteOf(JsonObject settings) =>
        settings["note"] is JsonValue v && v.TryGetValue<string>(out var note) ? note : "";

    /// <summary>メモリ上の整数の JsonValue は <see cref="NodeSettings.GetDouble"/> では読めないので、整数としても試す。</summary>
    static double ReadNumber(JsonObject settings, string key, double fallback)
    {
        if (settings[key] is not JsonValue v) return fallback;
        if (v.TryGetValue<double>(out var real) && double.IsFinite(real)) return real;
        return v.TryGetValue<int>(out var whole) ? whole : fallback;
    }
}
