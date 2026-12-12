// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

namespace Tumiki.Audio.Nodes;

/// <summary>SoundFont 音源と MIDI 加工ノードで共有する、リセットとパート指定の解析。</summary>
internal static class MidiPartMode
{
    /// <summary>指定された5種類の、完全で正しい SysEx だけを受け付ける。</summary>
    internal static bool IsResetSysEx(ReadOnlySpan<byte> data)
    {
        if (!IsCompleteSysEx(data)) return false;
        if (data.Length == 6 && data[1] == 0x7e)
            return data[3] == 9 && data[4] is 1 or 3; // GM / GM2 SYSTEM ON (すべての有効なデバイス ID)
        if (data.Length == 11 && data[1] == 0x41 && data[3] == 0x42 && data[4] == 0x12)
            return (data[5] == 0x40 || data[5] == 0) && data[6] == 0 && data[7] == 0x7f &&
                data[8] == 0 && ((data[5] + data[6] + data[7] + data[8] + data[9]) & 0x7f) == 0; // GS / MODE-1
        return data.Length == 9 && data[1] == 0x43 && (data[2] & 0xf0) == 0x10 &&
            data[3] == 0x4c && data[4] == 0 && data[5] == 0 && data[6] == 0x7e && data[7] == 0; // XG
    }

    /// <summary>GS / XG のパート指定を、0 始まりのチャンネルと通常音色 / ドラムに変換する。</summary>
    internal static bool TryReadPartModeSysEx(ReadOnlySpan<byte> data, out int channel, out bool percussion)
    {
        channel = 0;
        percussion = false;
        if (!IsCompleteSysEx(data)) return false;
        if (data.Length == 11 && data[1] == 0x41 && data[3] == 0x42 && data[4] == 0x12 &&
            data[5] == 0x40 && (data[6] & 0xf0) == 0x10 && data[7] == 0x15 && data[8] <= 2 &&
            ((data[5] + data[6] + data[7] + data[8] + data[9]) & 0x7f) == 0)
        {
            int block = data[6] & 0x0f; // GS は block 0 が ch10、1～9 が ch1～9、A～F が ch11～16
            channel = block == 0 ? 9 : block <= 9 ? block - 1 : block;
            percussion = data[8] != 0;
            return true;
        }
        if (data.Length == 9 && data[1] == 0x43 && (data[2] & 0xf0) == 0x10 && data[3] == 0x4c &&
            data[4] == 8 && data[5] < 16 && data[6] == 7 && data[7] <= 5)
        {
            channel = data[5];
            percussion = data[7] != 0;
            return true;
        }
        return false;
    }

    static bool IsCompleteSysEx(ReadOnlySpan<byte> data)
    {
        if (data.Length < 6 || data[0] != 0xf0 || data[^1] != 0xf7) return false;
        for (int i = 1; i < data.Length - 1; i++)
            if (data[i] > 0x7f) return false;
        return true;
    }

}
