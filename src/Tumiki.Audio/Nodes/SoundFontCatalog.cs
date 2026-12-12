// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using Tumiki.Audio.Resources;

namespace Tumiki.Audio.Nodes;

public enum SoundFontCatalogKind { None, Presets, Regions }

/// <summary>音声処理の状態を参照しない、読み込み時の一覧情報。</summary>
public interface ISoundFontCatalogEntry
{
    string SearchText { get; }
    string Detail { get; }
}

public sealed record SoundFontPresetInfo(int Bank, int Program, string Name) : ISoundFontCatalogEntry
{
    public string Kind => Bank == 128 ? Strings.SoundFont_KindDrum : Strings.SoundFont_KindMelody;
    public string SearchText { get; } = $"{Bank} {Program} {Name} {(Bank == 128 ? Strings.SoundFont_KindDrum : Strings.SoundFont_KindMelody)}";
    public string Detail => string.Format(Strings.SoundFont_PresetDetail, Bank, Program, Name, Kind);
}

public sealed record SoundFontRegionInfo(int Number, string Sample, int LowKey, int HighKey,
    int LowVelocity, int HighVelocity, int RootKey, string Keyswitch, string Trigger,
    string Conditions, string Status, string Detail) : ISoundFontCatalogEntry
{
    public string Keys => $"{LowKey}～{HighKey}";
    public string Velocities => $"{LowVelocity}～{HighVelocity}";
    public string SearchText { get; } = $"{Number} {Sample} {LowKey} {HighKey} {LowVelocity} {HighVelocity} {RootKey} {Keyswitch} {Trigger} {Conditions} {Status} {Detail}";
}
