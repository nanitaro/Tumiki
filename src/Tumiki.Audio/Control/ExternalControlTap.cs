// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using Tumiki.Audio.Engine;

namespace Tumiki.Audio.Control;

/// <summary>
/// 外部操作に割り当てた MIDI 入力を、ブロックごとに見て、CC とノートだけをリングへ入れる (オーディオスレッド。確保しない)。
/// 割り当てに合うかの判定と、操作への変換は、画面スレッドが行う (<see cref="ExternalControl.Pump"/>)。
/// </summary>
internal sealed class ExternalControlTap(MidiBuffer source, MidiControlRing ring) : IEngineTap
{
    public void BeforeTransport(int frames, Transport transport)
    {
        foreach (ref readonly var m in source.Messages)
        {
            if (m.IsSysEx) continue;
            var command = m.Command;
            if (command is 0xB0 or 0x90 or 0x80) ring.TryWrite(new MidiControlEvent(m.Status, m.Data1, m.Data2));
        }
    }

    public void AfterBlock(int frames, in TransportState state) { }
}
