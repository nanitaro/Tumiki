// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using NAudio.Midi;

namespace Tumiki.Audio.Nodes;

/// <summary>読み込んだ MIDI ファイルの中身 (拍の位置の順に並べたもの)。オーディオスレッドが読むだけなので、作ったあとは変えない。</summary>
sealed class MidiSequence
{
    public const int TicksPerQuarter = 480;

    public MidiSequence(double[] ppq, int[] raw, int[] sysEx, byte[][] sysExTable, double lengthPpq, double[]? tempoPpq = null, double[]? tempoBpm = null)
    {
        Ppq = ppq;
        Raw = raw;
        SysEx = sysEx;
        SysExTable = sysExTable;
        LengthPpq = lengthPpq;
        TempoPpq = tempoPpq ?? [];
        TempoBpm = tempoBpm ?? [];
    }

    /// <summary>テンポの変わる位置 (4 分音符 = 1)。昇順。</summary>
    public double[] TempoPpq { get; }

    /// <summary><see cref="TempoPpq"/> の位置から先のテンポ (BPM)。</summary>
    public double[] TempoBpm { get; }

    /// <summary>
    /// 位置 ppq のテンポ (BPM)。ファイルにテンポの指定がなければ null (画面のテンポは触らない)。
    /// 最初のテンポより前の位置は、最初のテンポとする。
    /// </summary>
    public double? TempoAt(double ppq)
    {
        if (TempoPpq.Length == 0) return null;
        int lo = 0, hi = TempoPpq.Length;
        while (lo < hi)
        {
            var mid = (lo + hi) / 2;
            if (TempoPpq[mid] <= ppq) lo = mid + 1;
            else hi = mid;
        }
        return TempoBpm[Math.Max(0, lo - 1)];
    }

    /// <summary>繰り返しの長さ。曲の長さを拍の区切りまで切り上げた長さで、最後のイベントがちょうど区切りにあるときは、次の拍まで延ばす。</summary>
    public double LoopLengthPpq
    {
        get
        {
            var length = Math.Max(1.0, Math.Ceiling(LengthPpq - 1e-9));
            return Ppq.Length > 0 && length <= Ppq[^1] ? Math.Floor(Ppq[^1]) + 1 : length;
        }
    }

    /// <summary>イベントの位置 (4 分音符 = 1)。昇順。</summary>
    public double[] Ppq { get; }

    /// <summary>短いメッセージ (status | data1 &lt;&lt; 8 | data2 &lt;&lt; 16)。</summary>
    public int[] Raw { get; }

    /// <summary>SysEx のイベントなら <see cref="SysExTable"/> の番号、そうでなければ -1。</summary>
    public int[] SysEx { get; }

    /// <summary>SysEx の本体 (F0 から F7 まで)。</summary>
    public byte[][] SysExTable { get; }

    /// <summary>曲の長さ (最後のイベント、または曲の終わりの印の位置)。</summary>
    public double LengthPpq { get; }

    public int Count => Ppq.Length;

    /// <summary>ppq 以上の最初のイベントの番号 (なければ Count)。</summary>
    public int LowerBound(double ppq)
    {
        int lo = 0, hi = Ppq.Length;
        while (lo < hi)
        {
            var mid = (lo + hi) / 2;
            if (Ppq[mid] < ppq) lo = mid + 1;
            else hi = mid;
        }
        return lo;
    }

    /// <summary>読めるファイルの大きさの上限 (細工したファイルで、メモリと時間を使い切らないように。ふつうの曲は数百 KB まで)。</summary>
    public const long MaxFileBytes = 16 * 1024 * 1024;

    /// <summary>読めるイベントの数の上限 (同上)。</summary>
    public const int MaxEvents = 2_000_000;

    /// <summary>
    /// ファイルを読む。すべてのトラックを 1 つに混ぜる。ファイルのテンポは、テンポの表として持つ (反映するかどうかは、ノードの設定)。
    /// 大きすぎるファイルと、分解能が 0 のファイルは、例外にする。token で、途中で止められる (NAudio の解析の中では止まらない)。
    /// </summary>
    public static MidiSequence Load(string path, CancellationToken token = default)
    {
        var size = new FileInfo(path).Length;
        if (size > MaxFileBytes) throw new InvalidDataException($"ファイルが大きすぎます ({size / 1024 / 1024} MB。上限は {MaxFileBytes / 1024 / 1024} MB)");
        token.ThrowIfCancellationRequested();
        var file = new MidiFile(new MemoryStream(File.ReadAllBytes(path)), false);
        token.ThrowIfCancellationRequested();
        if (file.DeltaTicksPerQuarterNote <= 0) throw new InvalidDataException("分解能 (4 分音符あたりのティック) が 0 です");
        var perQuarter = (double)file.DeltaTicksPerQuarterNote;
        var items = new List<(long Tick, int Order, int Raw, byte[]? SysEx)>();
        var order = 0;
        var seen = 0;
        long endTick = 0;
        var tempos = new List<(long Tick, double Bpm)>();
        for (int track = 0; track < file.Tracks; track++)
        {
            foreach (var e in file.Events[track])
            {
                if (++seen > MaxEvents) throw new InvalidDataException($"イベントが多すぎます (上限は {MaxEvents} 個)");
                if ((seen & 0xFFFF) == 0) token.ThrowIfCancellationRequested();
                endTick = Math.Max(endTick, e.AbsoluteTime); // 曲の終わりの印 (EndTrack) も、長さに数える
                if (e is TempoEvent tempo && tempo.MicrosecondsPerQuarterNote > 0) tempos.Add((e.AbsoluteTime, tempo.Tempo));
                switch (e.CommandCode)
                {
                    case MidiCommandCode.NoteOff:
                    case MidiCommandCode.NoteOn:
                    case MidiCommandCode.KeyAfterTouch:
                    case MidiCommandCode.ControlChange:
                    case MidiCommandCode.PatchChange:
                    case MidiCommandCode.ChannelAfterTouch:
                    case MidiCommandCode.PitchWheelChange:
                        items.Add((e.AbsoluteTime, order++, e.GetAsShortMessage(), null));
                        break;
                    case MidiCommandCode.Sysex when e is SysexEvent sysex:
                        // NAudio の Data は F0 と F7 を含まない
                        items.Add((e.AbsoluteTime, order++, 0, [0xF0, .. sysex.Data, 0xF7]));
                        break;
                }
            }
        }
        token.ThrowIfCancellationRequested();
        // 同じ位置のものは、読んだ順を保つ (ノートオフがノートオンより先に来ないように)
        items.Sort((a, b) => a.Tick != b.Tick ? a.Tick.CompareTo(b.Tick) : a.Order.CompareTo(b.Order));

        var ppq = new double[items.Count];
        var raw = new int[items.Count];
        var sysIndex = new int[items.Count];
        var table = new List<byte[]>();
        for (int i = 0; i < items.Count; i++)
        {
            ppq[i] = items[i].Tick / perQuarter;
            raw[i] = items[i].Raw;
            if (items[i].SysEx is { } bytes)
            {
                sysIndex[i] = table.Count;
                table.Add(bytes);
            }
            else
            {
                sysIndex[i] = -1;
            }
        }
        // 同じ位置に複数あれば、あとのものが効く (安定な並べ替え)
        var sortedTempos = tempos.Select((t, i) => (t.Tick, t.Bpm, Index: i)).OrderBy(t => t.Tick).ThenBy(t => t.Index).ToList();
        return new MidiSequence(ppq, raw, sysIndex, [.. table], endTick / perQuarter,
            [.. sortedTempos.Select(t => t.Tick / perQuarter)], [.. sortedTempos.Select(t => t.Bpm)]);
    }
}
