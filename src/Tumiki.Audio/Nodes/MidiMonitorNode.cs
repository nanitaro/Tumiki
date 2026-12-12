// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using Tumiki.Audio.Engine;
using Tumiki.Core.Graph;
using Tumiki.Audio.Resources;

namespace Tumiki.Audio.Nodes;

/// <summary>
/// MIDI モニターに記録された 1 件。Sequence は通し番号。SysEx のときは、本体の先頭 (SysExPreview) と、全体の長さ (SysExLength) を持つ。
/// </summary>
public readonly record struct MonitoredMidi(long Sequence, MidiMessage Message, long BlockTimestamp, byte[]? SysExPreview = null, int SysExLength = 0)
{
    /// <summary>人が読める形 (例: "ch1 ノートオン C4(60) 100")。</summary>
    public string Describe()
    {
        var m = Message;
        if (m.IsSysEx) return SysExInfo.Describe(SysExPreview ?? [], SysExLength);
        var ch = $"ch{m.Channel + 1}";
        return m.Command switch
        {
            0x90 when m.Data2 > 0 => string.Format(Strings.Monitor_NoteOn, ch, NoteName(m.Data1), m.Data2),
            0x90 or 0x80 => string.Format(Strings.Monitor_NoteOff, ch, NoteName(m.Data1)),
            0xA0 => string.Format(Strings.Monitor_PolyPressure, ch, NoteName(m.Data1), m.Data2),
            0xB0 => $"{ch} CC{m.Data1} = {m.Data2}{ControllerName(m.Data1)}",
            0xC0 => string.Format(Strings.Monitor_ProgramChange, ch, m.Data1, m.Data1 + 1),
            0xD0 => string.Format(Strings.Monitor_ChannelPressure, ch, m.Data1),
            0xE0 => string.Format(Strings.Monitor_PitchBend, ch, ((m.Data2 << 7) | m.Data1) - 8192),
            _ => string.Format(Strings.Monitor_System, m.Status, m.Data1, m.Data2),
        };
    }

    static string NoteName(int note) =>
        $"{new[] { "C", "C#", "D", "D#", "E", "F", "F#", "G", "G#", "A", "A#", "B" }[note % 12]}{note / 12 - 1}({note})";

    static string ControllerName(int cc) => cc switch
    {
        0 => Strings.Monitor_CcBankMsb,
        32 => Strings.Monitor_CcBankLsb,
        1 => Strings.Monitor_CcModulation,
        7 => Strings.Monitor_CcVolume,
        10 => Strings.Monitor_CcPan,
        11 => Strings.Monitor_CcExpression,
        64 => Strings.Monitor_CcSustain,
        120 => Strings.Monitor_CcAllSoundOff,
        121 => Strings.Monitor_CcResetAll,
        123 => Strings.Monitor_CcAllNotesOff,
        _ => "",
    };
}

/// <summary>
/// MIDI モニター。通ったメッセージを記録して、そのまま出力へ流す。
/// 記録はオーディオスレッドが書き、画面スレッドが読む。各要素の前後に通し番号を書き、読み手は前後が一致したものだけを使う
/// (書いている途中の要素を読まない)。
/// </summary>
public sealed class MidiMonitorNode : IAudioNode
{
    public const string TypeId = "util.midimonitor";

    const int Capacity = 256;

    /// <summary>表示のために、SysEx の本体のうち写しておく長さ (名前の判定に足りる長さ)。</summary>
    const int PreviewBytes = 24;

    struct Slot
    {
        public long SequenceBefore;
        public MidiMessage Message;
        public long Timestamp;
        public int SysExLength;
        public int PreviewLength;
        public byte[]? Preview;
        public long SequenceAfter;
    }

    readonly Slot[] _slots = CreateSlots();

    static Slot[] CreateSlots()
    {
        var slots = new Slot[Capacity];
        for (int i = 0; i < slots.Length; i++) slots[i].Preview = new byte[PreviewBytes]; // オーディオスレッドで確保しないよう、あらかじめ用意する
        return slots;
    }
    long _written;
    readonly MidiMonitorState _state = new();
    long _stateVersion;

    /// <summary>UI スレッド用。失敗時の destination は表示せず、次の更新で再試行する。</summary>
    public bool TryReadState(MidiMonitorState destination)
    {
        var version = Volatile.Read(ref _stateVersion);
        if ((version & 1) != 0) return false;
        _state.CopyTo(destination);
        Thread.MemoryBarrier();
        return version == Volatile.Read(ref _stateVersion);
    }

    public MidiMonitorNode(System.Text.Json.Nodes.JsonObject settings) { }

    public IReadOnlyList<PortInfo> Ports { get; } = [PortInfo.MidiIn("in", "MIDI"), PortInfo.MidiOut("out", "MIDI")];

    public void Prepare(EngineFormat format) { }

    // 表示設定の変更でログ・追跡状態を失わないよう、ノードを作り直さない。
    public bool TryApplySettings(System.Text.Json.Nodes.JsonObject settings) => true;

    public void Process(ProcessContext context)
    {
        var input = context.MidiInputs[0];
        context.MidiOutputs[0].AddRange(input);
        var now = System.Diagnostics.Stopwatch.GetTimestamp();
        var written = _written;
        if (input.Count == 0) return;
        Interlocked.Increment(ref _stateVersion);
        foreach (ref readonly var m in input.Messages)
        {
            _state.Apply(m, m.IsSysEx ? input.GetSysEx(m) : default, now);
            ref var slot = ref _slots[written % Capacity];
            var sequence = written + 1;
            Volatile.Write(ref slot.SequenceBefore, -sequence); // 書いている途中の印
            slot.Message = m;
            slot.Timestamp = now;
            if (m.IsSysEx)
            {
                var body = input.GetSysEx(m);
                slot.SysExLength = body.Length;
                slot.PreviewLength = Math.Min(body.Length, PreviewBytes);
                body[..slot.PreviewLength].CopyTo(slot.Preview);
            }
            else
            {
                slot.SysExLength = 0;
                slot.PreviewLength = 0;
            }
            Volatile.Write(ref slot.SequenceAfter, sequence);
            Volatile.Write(ref slot.SequenceBefore, sequence);
            written++;
        }
        Interlocked.Increment(ref _stateVersion);
        Volatile.Write(ref _written, written);
    }

    /// <summary>新しいものから最大 count 件を返す (画面スレッド)。</summary>
    public IReadOnlyList<MonitoredMidi> Recent(int count)
    {
        var written = Volatile.Read(ref _written);
        var result = new List<MonitoredMidi>(Math.Min(count, Capacity));
        for (long i = written; i > Math.Max(0, written - Math.Min(count, Capacity)); i--)
        {
            ref var slot = ref _slots[(i - 1) % Capacity];
            var before = Volatile.Read(ref slot.SequenceBefore);
            var message = slot.Message;
            var timestamp = slot.Timestamp;
            var sysExLength = slot.SysExLength;
            var preview = slot.PreviewLength > 0 ? slot.Preview.AsSpan(0, slot.PreviewLength).ToArray() : null;
            var after = Volatile.Read(ref slot.SequenceAfter);
            if (before == i && after == i) result.Add(new MonitoredMidi(i, message, timestamp, preview, sysExLength));
        }
        return result;
    }

    /// <summary>これまでに記録した件数。</summary>
    public long TotalCount => Volatile.Read(ref _written);

    public void Dispose() { }
}
