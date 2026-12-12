// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace Tumiki.Plugins.Control;

/// <summary>プログラムチェンジをどう扱うか。</summary>
public enum ProgramChangeMode
{
    /// <summary>マップに登録があればマップ。なければ VST3 はプログラム用パラメータ、VST2 は素通し。</summary>
    Auto,
    /// <summary>VST3: プログラムリストのパラメータ (kIsProgramChange) を動かす。</summary>
    Parameter,
    /// <summary>VST2: effSetProgram でプラグインのプログラムを切り替える。</summary>
    SetProgram,
    /// <summary>MIDI のまま渡す (VST2)。VST3 では NAudio.Vst3 の標準の扱い。</summary>
    Passthrough,
    /// <summary>ホスト側のプログラムマップだけを使う。登録がなければ何もしない。</summary>
    Map,
    /// <summary>捨てる。</summary>
    Ignore,
}

/// <summary>バンクセレクト (CC0 = MSB, CC32 = LSB) をプログラムの番号にどう足すか。</summary>
public enum BankMode
{
    /// <summary>プラグインが CC0/CC32 を受け付けていれば足さない。そうでなく、プログラムが 128 個より多ければ MSB × 128 を足す。</summary>
    Auto,
    None,
    Msb,
    Lsb,
    MsbLsb,
}

/// <summary>
/// ホスト側のプログラムマップの 1 行。(チャンネル, MSB, LSB, プログラム) が一致したら、保存した状態かプリセットファイルを読み込む。
/// Channel = 0、Msb / Lsb = -1 は「どれでも」。
/// </summary>
public sealed record ProgramMapEntry
{
    public int Channel { get; init; }
    public int Msb { get; init; } = -1;
    public int Lsb { get; init; } = -1;
    public int Program { get; init; }
    public string Label { get; init; } = "";
    /// <summary>プリセットファイルのパス (.vstpreset / .fxp / .fxb)。State より後に見る。</summary>
    public string? File { get; init; }
    /// <summary>保存したプラグインの状態 (Base64)。</summary>
    public string? State { get; init; }

    public bool Matches(int channel, int msb, int lsb, int program) =>
        Program == program && (Channel == 0 || Channel == channel) && (Msb < 0 || Msb == msb) && (Lsb < 0 || Lsb == lsb);
}

/// <summary>ノードごとのプログラムチェンジの設定。ノードの設定の "programChange" に保存する。</summary>
public sealed record ProgramChangeSettings
{
    public ProgramChangeMode Mode { get; init; } = ProgramChangeMode.Auto;
    public BankMode BankMode { get; init; } = BankMode.Auto;
    /// <summary>プログラムを切り替える前に、そのチャンネルの音を止める。</summary>
    public bool AllNotesOff { get; init; }
    public List<ProgramMapEntry> Map { get; init; } = [];
    /// <summary>VST3: チャンネル (1〜16) → プログラム用パラメータの ID。自動の対応づけを上書きする。</summary>
    public Dictionary<int, uint> ChannelParameters { get; init; } = [];

    static readonly JsonSerializerOptions s_options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() },
    };

    public static ProgramChangeSettings From(JsonObject settings)
    {
        try
        {
            return settings["programChange"]?.Deserialize<ProgramChangeSettings>(s_options) ?? new();
        }
        catch (JsonException)
        {
            return new();
        }
    }

    public void WriteTo(JsonObject settings) => settings["programChange"] = JsonSerializer.SerializeToNode(this, s_options);
}
