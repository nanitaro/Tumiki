// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Text.Json.Nodes;
using Tumiki.Audio.Engine;
using Tumiki.Core.Graph;

namespace Tumiki.Audio.Nodes;

/// <summary>
/// MIDI リセットの種類。Template の 3 バイト目 (添字 2) が、デバイス ID の場所。
/// Roland のチェックサムはアドレスとデータだけで計算するので、デバイス ID を変えても作り直さなくてよい。
/// </summary>
public sealed record MidiResetKind(string Id, string Label, byte[] Template, byte DefaultDeviceId);

/// <summary>
/// MIDI リセット。設定欄で選んだリセット (GM / GM2 / GS / MODE-1 / MODE-2 / XG) の SysEx を、ボタンを押したときに送る。
/// 前の曲のリズムパート指定などが音源に残ったときに、手で戻せるようにするため。
/// 画面スレッドが <see cref="Send"/> でリングに入れ、オーディオスレッドが次のブロックの先頭で出す (鍵盤と同じ。メモリは確保しない)。
/// 入力の MIDI はそのまま通すので、MIDI 入力と音源の間に挟める。
/// 設定 (選んだ種類と、種類ごとのデバイス ID) は画面だけで使うので、変えてもノードは作り直さない。
/// </summary>
public sealed class MidiResetNode : IAudioNode
{
    public const string TypeId = "util.midi.reset";

    /// <summary>ためておける要求の数。1 ブロックの間に、人の手でこれ以上は押せない。</summary>
    const int Capacity = 16;

    public static IReadOnlyList<MidiResetKind> Kinds { get; } =
    [
        new("gm", "GM SYSTEM ON", [0xF0, 0x7E, 0x7F, 0x09, 0x01, 0xF7], 0x7F),
        new("gm2", "GM2 SYSTEM ON", [0xF0, 0x7E, 0x7F, 0x09, 0x03, 0xF7], 0x7F),
        new("gs", "GS RESET", [0xF0, 0x41, 0x10, 0x42, 0x12, 0x40, 0x00, 0x7F, 0x00, 0x41, 0xF7], 0x10),
        new("mode1", "Single Module Mode (MODE-1)", [0xF0, 0x41, 0x10, 0x42, 0x12, 0x00, 0x00, 0x7F, 0x00, 0x01, 0xF7], 0x10),
        new("mode2", "Double Module Mode (MODE-2)", [0xF0, 0x41, 0x10, 0x42, 0x12, 0x00, 0x00, 0x7F, 0x01, 0x00, 0xF7], 0x10),
        new("xg", "XG SYSTEM ON", [0xF0, 0x43, 0x10, 0x4C, 0x00, 0x00, 0x7E, 0x00, 0xF7], 0x10),
    ];

    readonly int[] _ring = new int[Capacity];
    readonly byte[] _scratch = new byte[16];
    long _write;
    long _read;

    public MidiResetNode(JsonObject settings) { }

    public IReadOnlyList<PortInfo> Ports { get; } = [PortInfo.MidiIn("in", "MIDI"), PortInfo.MidiOut("out", "MIDI")];

    public bool TryApplySettings(JsonObject settings) => true;

    /// <summary>種類の番号。知らない ID なら 0 (GM)。</summary>
    public static int IndexOf(string? id)
    {
        for (int i = 0; i < Kinds.Count; i++)
            if (Kinds[i].Id == id) return i;
        return 0;
    }

    /// <summary>設定で選ばれている種類の番号。</summary>
    public static int SelectedIndex(JsonObject settings) =>
        IndexOf(settings["reset"] is JsonValue v && v.TryGetValue<string>(out var id) ? id : null);

    /// <summary>設定に覚えたデバイス ID。項目がないか、範囲 (0x00〜0x7F) の外なら、その種類の既定値。</summary>
    public static byte DeviceIdOf(JsonObject settings, int kindIndex)
    {
        var kind = Kinds[kindIndex];
        if (settings["deviceIds"] is JsonObject ids && ids[kind.Id] is JsonValue v && v.TryGetValue<int>(out var id) && id is >= 0 and <= 0x7F)
            return (byte)id;
        return kind.DefaultDeviceId;
    }

    /// <summary>
    /// 画面で入力したデバイス ID (16 進数) を読む。"7F"、"0x7F"、"7Fh" の書き方を受け付ける。
    /// SysEx のデータは 7 ビットなので、0x00〜0x7F の外は受け付けない。
    /// </summary>
    public static bool TryParseDeviceId(string? text, out byte deviceId)
    {
        deviceId = 0;
        var s = text?.Trim() ?? "";
        if (s.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) s = s[2..];
        else if (s.EndsWith('h') || s.EndsWith('H')) s = s[..^1];
        if (s.Length is 0 or > 2 || !int.TryParse(s, System.Globalization.NumberStyles.AllowHexSpecifier, null, out var value) || value > 0x7F)
            return false;
        deviceId = (byte)value;
        return true;
    }

    /// <summary>デバイス ID を、画面に出す 16 進数 2 桁にする。</summary>
    public static string FormatDeviceId(byte deviceId) => deviceId.ToString("X2");

    /// <summary>送るバイト列を作る (画面とテスト用。メモリを確保する)。</summary>
    public static byte[] Build(int kindIndex, byte deviceId)
    {
        var data = new byte[Kinds[kindIndex].Template.Length];
        Write(kindIndex, deviceId, data);
        return data;
    }

    /// <summary>送るバイト列を destination に書き、長さを返す (メモリは確保しない)。</summary>
    public static int Write(int kindIndex, byte deviceId, Span<byte> destination)
    {
        var template = Kinds[kindIndex].Template;
        template.CopyTo(destination);
        destination[2] = (byte)(deviceId & 0x7F);
        return template.Length;
    }

    /// <summary>エンジンを動かす前に呼ばれる (オーディオスレッドは止まっている)。止まっている間に押した分は、開始と同時に送らないよう捨てる。</summary>
    public void Prepare(EngineFormat format) => Volatile.Write(ref _read, Volatile.Read(ref _write));

    /// <summary>リセットを 1 つ送る (画面スレッドからだけ呼ぶ)。いっぱいなら捨てて false。</summary>
    public bool Send(int kindIndex, byte deviceId)
    {
        if ((uint)kindIndex >= (uint)Kinds.Count) return false;
        var write = _write;
        if (write - Volatile.Read(ref _read) >= Capacity) return false;
        _ring[write % Capacity] = kindIndex | ((deviceId & 0x7F) << 8);
        Volatile.Write(ref _write, write + 1);
        return true;
    }

    public void Process(ProcessContext context)
    {
        var output = context.MidiOutputs[0];
        // リセットは、同じブロックに来たノートより前に置く (リセットのあとに鳴らした音が、消されないように)
        var write = Volatile.Read(ref _write);
        var read = _read;
        for (; read < write; read++)
        {
            var entry = _ring[read % Capacity];
            var length = Write(entry & 0xFF, (byte)(entry >> 8), _scratch);
            output.AddSysEx(0, _scratch.AsSpan(0, length));
        }
        Volatile.Write(ref _read, read);

        var input = context.MidiInputs[0];
        foreach (ref readonly var m in input.Messages) output.AddFrom(input, m);
    }

    public void Dispose() { }
}
