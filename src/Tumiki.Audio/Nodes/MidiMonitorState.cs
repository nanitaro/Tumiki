// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using Tumiki.Audio.Engine;

namespace Tumiki.Audio.Nodes;

/// <summary>モニターが観測した状態。未受信の数値は -1。音源内部の発音状態ではない。</summary>
public sealed class MidiMonitorChannelState
{
    public int Program { get; internal set; } = -1;
    public int PitchBend { get; internal set; } = -1;
    public int Pressure { get; internal set; } = -1;
    public int Velocity { get; internal set; } = -1;
    public bool? Percussion { get; internal set; }
    public long LastActivity { get; internal set; }
    public int[] Controllers { get; } = new int[128];
    public int[] Held { get; } = new int[128];
    public bool[] Sustained { get; } = new bool[128];
    public int[] PolyPressure { get; } = new int[128];

    public MidiMonitorChannelState()
    {
        Array.Fill(Controllers, -1);
        Array.Fill(PolyPressure, -1);
    }

    internal void CopyTo(MidiMonitorChannelState target)
    {
        target.Program = Program;
        target.PitchBend = PitchBend;
        target.Pressure = Pressure;
        target.Velocity = Velocity;
        target.Percussion = Percussion;
        target.LastActivity = LastActivity;
        Controllers.CopyTo(target.Controllers, 0);
        Held.CopyTo(target.Held, 0);
        Sustained.CopyTo(target.Sustained, 0);
        PolyPressure.CopyTo(target.PolyPressure, 0);
    }

    internal void Apply(in MidiMessage message, long timestamp)
    {
        LastActivity = timestamp;
        int key = message.Data1, value = message.Data2;
        if (key > 127 || value > 127) return;
        switch (message.Command)
        {
            case 0x90 when value > 0:
                if (Held[key] < int.MaxValue) Held[key]++;
                Velocity = value;
                break;
            case 0x80:
            case 0x90:
                if (Held[key] > 0)
                {
                    Held[key]--;
                    if (Controllers[64] >= 64) Sustained[key] = true;
                }
                break;
            case 0xA0: PolyPressure[key] = value; break;
            case 0xC0: Program = key; break;
            case 0xD0: Pressure = key; break;
            case 0xE0: PitchBend = (value << 7) | key; break;
            case 0xB0:
                Controllers[key] = value;
                switch (key)
                {
                    case 64 when value < 64: Array.Clear(Sustained); break;
                    case 120: ClearNotes(); break;
                    case 121:
                        // 音色・バンク・音量・パン・エフェクト送信量は保持する。
                        Controllers[1] = 0;
                        Controllers[11] = 127;
                        Controllers[64] = 0;
                        PitchBend = 8192;
                        Pressure = 0;
                        Array.Fill(PolyPressure, 0);
                        Array.Clear(Sustained);
                        break;
                    case 123 or 124 or 125 or 126 or 127:
                        for (int i = 0; i < 128; i++)
                        {
                            if (Held[i] > 0 && Controllers[64] >= 64) Sustained[i] = true;
                            Held[i] = 0;
                        }
                        break;
                }
                break;
        }
    }

    void ClearNotes()
    {
        Array.Clear(Held);
        Array.Clear(Sustained);
        Array.Fill(PolyPressure, -1);
    }

    internal void Reset(bool percussion)
    {
        ClearNotes();
        Array.Fill(Controllers, -1);
        Controllers[0] = Controllers[32] = Controllers[1] = Controllers[64] = 0;
        Controllers[7] = 100;
        Controllers[10] = 64;
        Controllers[11] = 127;
        Program = 0;
        PitchBend = 8192;
        Pressure = 0;
        Velocity = -1;
        Percussion = percussion;
        LastActivity = 0;
    }
}

/// <summary>UI が再利用する16チャンネル分の読み取り先。</summary>
public sealed class MidiMonitorState
{
    public MidiMonitorChannelState[] Channels { get; } = Enumerable.Range(0, 16).Select(_ => new MidiMonitorChannelState()).ToArray();
    /// <summary>最後に受けたリセットの種類 ("GM" / "GM2" / "GS" / "XG")。null はまだ受けていない (表示するときに「未受信」と訳す)。</summary>
    public string? Mode { get; internal set; }

    internal void CopyTo(MidiMonitorState target)
    {
        target.Mode = Mode;
        for (int i = 0; i < 16; i++) Channels[i].CopyTo(target.Channels[i]);
    }

    internal void Apply(in MidiMessage message, ReadOnlySpan<byte> sysEx, long timestamp)
    {
        if (message.IsChannelMessage) Channels[message.Channel].Apply(message, timestamp);
        else if (message.IsSysEx)
        {
            if (MidiPartMode.IsResetSysEx(sysEx))
            {
                Mode = sysEx[1] == 0x7e ? (sysEx[4] == 3 ? "GM2" : "GM") : sysEx[1] == 0x41 ? "GS" : "XG";
                for (int i = 0; i < 16; i++) Channels[i].Reset(i == 9);
            }
            else if (MidiPartMode.TryReadPartModeSysEx(sysEx, out int channel, out bool percussion))
                Channels[channel].Percussion = percussion;
        }
        else if (message.Status == 0xff)
        {
            // System Reset は音源ごとの初期状態が異なるため、値は再び未受信にする。
            Mode = null;
            foreach (var channel in Channels)
            {
                channel.Reset(false);
                Array.Fill(channel.Controllers, -1);
                channel.Program = channel.PitchBend = channel.Pressure = -1;
                channel.Percussion = null;
            }
        }
    }
}
