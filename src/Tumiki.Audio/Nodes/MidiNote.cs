// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using Tumiki.Audio.Engine;

namespace Tumiki.Audio.Nodes;

// MIDI の道具のノード (MIDI を受け取って、加工して MIDI を出す)。
// ノートを加工するものは、ノートオンで決めた行き先 (音の高さ、出力) を覚えて、ノートオフを同じところへ送る。
// 鳴らしている間に設定を変えても、ノートオフが別の音や別の出力へ行って、音が鳴りっぱなしになることがないようにするため。

/// <summary>ノートの加工のための、ノートオンかノートオフかの見分け。</summary>
static class MidiNote
{
    /// <summary>ノートオン (ベロシティ 0 のノートオンは、ノートオフとして扱う)。</summary>
    public static bool IsOn(in MidiMessage m) => m.Command == 0x90 && m.Data2 > 0;

    public static bool IsOff(in MidiMessage m) => m.Command == 0x80 || (m.Command == 0x90 && m.Data2 == 0);

    public static bool IsPolyPressure(in MidiMessage m) => m.Command == 0xA0;

    /// <summary>チャンネルの指定 (0 = すべて、1〜16) に合うか。チャンネルのないメッセージは、合わないものとして扱う。</summary>
    public static bool Matches(in MidiMessage m, int channel) => m.IsChannelMessage && (channel == 0 || m.Channel == channel - 1);

    public static int Key(in MidiMessage m) => m.Channel * 128 + m.Data1;
}
