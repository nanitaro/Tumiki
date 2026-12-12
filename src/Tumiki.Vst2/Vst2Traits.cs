// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using Tumiki.Vst2.Interop;

namespace Tumiki.Vst2;

/// <summary>プラグインが問い合わせに答えた、性格 (種類とオーディオ・MIDI の入出力)。</summary>
/// <param name="IsInstrument">インストゥルメント (カテゴリかフラグ)。</param>
/// <param name="AcceptsMidi">MIDI を受け取れる (インストゥルメント、または canDo で対応と答えた)。</param>
/// <param name="SendsMidi">MIDI を出せる (canDo で対応と答えた)。</param>
/// <param name="IsContainer">1 つのファイルに複数のプラグインが入っている (シェル)。</param>
/// <param name="IsOffline">オフライン処理用で、リアルタイムでは使えない。</param>
public sealed record Vst2Traits(
    bool IsInstrument,
    bool AcceptsMidi,
    bool SendsMidi,
    bool IsContainer,
    bool IsOffline,
    int AudioInputs,
    int AudioOutputs,
    VstEffectCategory Category)
{
    /// <summary>MIDI を受けて MIDI を出すだけで、オーディオの出力がない。</summary>
    public bool IsMidiEffect => !IsInstrument && AudioOutputs == 0 && (AcceptsMidi || SendsMidi);

    /// <summary>オーディオ入力がなく、MIDI で鳴らすもの。</summary>
    public bool IsGenerator => !IsInstrument && AudioInputs == 0 && AudioOutputs > 0 && AcceptsMidi;
}

public static class Vst2TraitsExtensions
{
    /// <summary>プラグインに問い合わせて、性格を調べる。</summary>
    public static Vst2Traits GetTraits(this Vst2Plugin plugin)
    {
        var category = plugin.Category;
        var instrument = plugin.Flags.HasFlag(VstEffectFlags.Instrument) || category == VstEffectCategory.Instrument;
        return new Vst2Traits(
            instrument,
            instrument || plugin.CanDo("receiveVstMidiEvent") == 1,
            plugin.CanDo("sendVstMidiEvent") == 1,
            category == VstEffectCategory.Container,
            category == VstEffectCategory.Offline,
            Math.Max(0, plugin.NumInputs),
            Math.Max(0, plugin.NumOutputs),
            category);
    }
}

/// <summary>入力・出力の 1 本 (ピン) の性質。Label が空のプラグインもある。</summary>
public sealed record Vst2PinInfo(string Label, string ShortLabel, bool IsActive, bool IsStereo);
