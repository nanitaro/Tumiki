// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

namespace Tumiki.Core.Graph;

public enum PortKind
{
    /// <summary>オーディオ 1 チャンネル。</summary>
    Audio,
    Midi,
}

public enum PortDirection
{
    Input,
    Output,
}

/// <summary>ノードの入出力ポート。Id はノード内で一意。</summary>
public sealed record PortInfo(string Id, string Name, PortKind Kind, PortDirection Direction)
{
    public static PortInfo AudioIn(string id, string name) => new(id, name, PortKind.Audio, PortDirection.Input);
    public static PortInfo AudioOut(string id, string name) => new(id, name, PortKind.Audio, PortDirection.Output);
    public static PortInfo MidiIn(string id, string name) => new(id, name, PortKind.Midi, PortDirection.Input);
    public static PortInfo MidiOut(string id, string name) => new(id, name, PortKind.Midi, PortDirection.Output);
}
