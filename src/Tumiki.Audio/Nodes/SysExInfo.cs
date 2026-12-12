// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Text;
using Tumiki.Audio.Resources;

namespace Tumiki.Audio.Nodes;

/// <summary>SysEx の中身を人が読める形にする (MIDI モニターの診断用)。リセットや、リズムパートの指定など、音色に効くものは名前を出す。</summary>
public static class SysExInfo
{
    /// <summary>
    /// 説明の文字列。data は F0 から始まる本体の先頭 (全体でなくてよい)。totalLength は SysEx 全体のバイト数。
    /// 例: "GS リセット [F0 41 10 42 12 40 00 7F 00 41 F7]"
    /// </summary>
    public static string Describe(ReadOnlySpan<byte> data, int totalLength)
    {
        var name = Name(data);
        var hex = Hex(data, totalLength);
        return name == null ? $"SysEx {hex}" : $"{name} [{hex}]";
    }

    /// <summary>先頭の 16 バイトまでを 16 進数で。続きがあれば「… (全体 n バイト)」を付ける。</summary>
    public static string Hex(ReadOnlySpan<byte> data, int totalLength)
    {
        var shown = Math.Min(data.Length, 16);
        var sb = new StringBuilder(shown * 3 + 24);
        for (int i = 0; i < shown; i++)
        {
            if (i > 0) sb.Append(' ');
            sb.Append(data[i].ToString("X2"));
        }
        if (totalLength > shown) sb.Append(string.Format(Strings.SysEx_Total, totalLength));
        return sb.ToString();
    }

    /// <summary>名前のわかるものは名前を返す。わからなければ null。</summary>
    public static string? Name(ReadOnlySpan<byte> d)
    {
        if (d.Length < 3 || d[0] != 0xF0) return null;

        switch (d[1])
        {
            // ユニバーサル・ノンリアルタイム
            case 0x7E when d.Length >= 6 && d[3] == 0x09:
                return d[4] switch { 1 => Strings.SysEx_GmOn, 2 => Strings.SysEx_GmOff, 3 => Strings.SysEx_Gm2On, _ => null };
            case 0x7E when d.Length >= 5 && d[3] == 0x06 && d[4] == 0x01:
                return Strings.SysEx_DeviceInquiry;

            // ユニバーサル・リアルタイム
            case 0x7F when d.Length >= 8 && d[3] == 0x04:
                return d[4] switch
                {
                    1 => string.Format(Strings.SysEx_MasterVolume, (d[6] << 7) | d[5]),
                    2 => Strings.SysEx_MasterBalance,
                    3 => Strings.SysEx_MasterFineTuning,
                    4 => Strings.SysEx_MasterCoarseTuning,
                    _ => null,
                };

            // Roland
            case 0x41 when d.Length >= 8:
                return RolandName(d);

            // Yamaha
            case 0x43 when d.Length >= 8:
                return YamahaName(d);
        }
        return null;
    }

    static string? RolandName(ReadOnlySpan<byte> d)
    {
        // F0 41 dev model 12 a1 a2 a3 data... sum F7  (model 42 = GS, 45 = 表示、など)
        var model = d[3];
        if (d[4] != 0x12 || d.Length < 10) return model == 0x45 ? Strings.SysEx_RolandDisplay : null;
        int a1 = d[5], a2 = d[6], a3 = d[7];
        if (model == 0x45) return Strings.SysEx_RolandDisplaySc55;
        if (model != 0x42) return string.Format(Strings.SysEx_RolandData, model);

        if (a1 == 0x40 && a2 == 0x00 && a3 == 0x7F) return Strings.SysEx_GsReset;
        // SC-88 以降のシステムモード (音源を 1 台分にするか 2 台分にするか)。切り替えると GS リセットもかかる
        if (a1 == 0x00 && a2 == 0x00 && a3 == 0x7F)
            return d[8] switch { 0 => Strings.SysEx_GsModeSingle, 1 => Strings.SysEx_GsModeDouble, _ => Strings.SysEx_GsMode };
        if (a1 == 0x40 && a2 == 0x00 && a3 == 0x04) return Strings.SysEx_GsMasterVolume;
        if (a1 == 0x40 && a2 == 0x00 && a3 == 0x00) return Strings.SysEx_GsMasterTuning;
        if (a1 == 0x40 && a2 == 0x00 && a3 == 0x05) return Strings.SysEx_GsMasterKeyShift;
        if (a1 == 0x40 && a2 == 0x00 && a3 == 0x06) return Strings.SysEx_GsMasterPan;
        if (a1 == 0x40 && (a2 & 0xF0) == 0x10)
        {
            var part = PartOf(a2);
            if (a3 == 0x15)
                return string.Format(Strings.SysEx_GsRhythmPart, part, d[8] switch { 0 => Strings.SysEx_GsRhythmNone, 1 or 2 => string.Format(Strings.SysEx_GsDrumMap, d[8]), _ => "?" });
            if (a3 == 0x00) return string.Format(Strings.SysEx_GsPartProgram, part);
            return string.Format(Strings.SysEx_GsPartSetting, part, a1, a2, a3);
        }
        if (a1 == 0x40 && a2 is 0x01)
            return string.Format(Strings.SysEx_GsSystem, a1, a2, a3);
        if (a1 == 0x41) return string.Format(Strings.SysEx_GsDrumSetup, a1, a2, a3);
        return string.Format(Strings.SysEx_GsData, a1, a2, a3);
    }

    /// <summary>GS のアドレスのブロック (0x1X) が表すパート番号 (1〜16)。0x10 がパート 10、0x11〜0x19 がパート 1〜9、0x1A〜0x1F がパート 11〜16。</summary>
    static int PartOf(int block)
    {
        var x = block & 0x0F;
        return x == 0 ? 10 : x <= 9 ? x : x + 1;
    }

    static string? YamahaName(ReadOnlySpan<byte> d)
    {
        // F0 43 1n 4C a1 a2 a3 data... F7  (4C = XG)
        if ((d[2] & 0xF0) != 0x10 || d[3] != 0x4C) return null;
        int a1 = d[4], a2 = d[5], a3 = d[6];
        if (a1 == 0x00 && a2 == 0x00 && a3 == 0x7E) return Strings.SysEx_XgOn;
        if (a1 == 0x00 && a2 == 0x00 && a3 == 0x7F) return Strings.SysEx_XgAllReset;
        if (a1 == 0x00 && a2 == 0x00 && a3 == 0x7D) return Strings.SysEx_XgDrumReset;
        if (a1 == 0x08 && a3 == 0x07 && d.Length >= 9)
            return string.Format(Strings.SysEx_XgPartMode, a2 + 1, d[7] switch { 0 => Strings.SysEx_XgNormal, >= 1 and <= 5 => string.Format(Strings.SysEx_XgDrum, d[7]), _ => "?" });
        return string.Format(Strings.SysEx_XgData, a1, a2, a3);
    }
}
