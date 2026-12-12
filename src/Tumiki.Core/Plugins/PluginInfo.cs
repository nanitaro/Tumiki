// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using Tumiki.Core.Resources;

namespace Tumiki.Core.Plugins;

public enum PluginKind
{
    Effect,
    Instrument,
    Other,
    /// <summary>MIDI を受け取って MIDI を出すだけのプラグイン (オーディオの出力がない)。</summary>
    MidiEffect,
}

/// <summary>スキャン用ホストがプラグインのファイル 1 つから取り出す、クラス 1 つ分の情報。</summary>
/// <param name="HasEditor">エディタを持つか。VST3 だけ、スキャンのときに別プロセスで確かめる。null は不明 (ほかの形式、確かめる途中で落ちたものなど)。</param>
public sealed record PluginClassEntry(string ClassId, string Name, string Vendor, string SubCategories, PluginKind Kind, bool? HasEditor = null);

/// <summary>プラグインの一覧に出す情報。1 つのファイルに複数のクラスが入っていることがある。</summary>
/// <param name="HasEditor">エディタを持つか (<see cref="PluginClassEntry.HasEditor"/>)。null は不明。</param>
public sealed record PluginInfo(
    string Path,
    string ClassId,
    string Name,
    string Vendor,
    string SubCategories,
    PluginKind Kind,
    int Bitness,
    string Format = "VST3",
    bool? HasEditor = null)
{
    public bool IsInstrument => Kind == PluginKind.Instrument;

    /// <summary>画面に出すビット数。32bit のプラグインは、別プロセス (ブリッジ) で動かす。</summary>
    public string BitnessLabel => Bitness == 32 ? Strings.Plugin_Bitness32 : $"{Bitness}bit";

    public string KindLabel => Kind switch
    {
        PluginKind.Instrument => Strings.Plugin_Kind_Instrument,
        PluginKind.Effect => Strings.Plugin_Kind_Effect,
        PluginKind.MidiEffect => Strings.Plugin_Kind_MidiEffect,
        _ => Strings.Plugin_Kind_Other,
    };
}

/// <summary>ファイルごとのスキャン結果 (キャッシュの単位)。</summary>
/// <param name="Transient">
/// 次のスキャンでもう一度試すべき失敗か (ホストがない、時間切れなど)。エラーの文は表示言語で変わるので、判定はこの印で行う。
/// 印を足す前の古いキャッシュは false で読まれる (読む側が、古い日本語の文でも判定する)。
/// </param>
/// <param name="EditorProbed">
/// VST3 のエディタの有無を確かめ終えたか (途中で落ちて不明のものも、終えたとみなし、ファイルが変わるまで試し直さない)。
/// 印を足す前の古いキャッシュは false で読まれ、次のスキャンで、エディタの確認だけを行う。
/// </param>
public sealed record PluginFileScan(
    string Path,
    long LastWriteTicks,
    int Bitness,
    List<PluginClassEntry> Classes,
    string? Error,
    bool Transient = false,
    bool EditorProbed = false);
