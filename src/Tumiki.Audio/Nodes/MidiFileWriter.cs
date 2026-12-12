// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using NAudio.Midi;

namespace Tumiki.Audio.Nodes;

/// <summary>MIDI 録音データを標準 MIDI ファイルに変換し、既存のファイルを上書きせずに保存する。</summary>
internal static class MidiFileWriter
{
    /// <summary>
    /// 標準 MIDI ファイルへ書く。名前がすでにあれば、番号を付けた名前にして、書いたファイルの名前を返す。
    /// SysEx は、<paramref name="sysExLength"/> が 0 でないイベントで、本体 (F0 から F7 まで) は <paramref name="sysExBytes"/> の中の位置と長さで指す
    /// (SysEx がなければ、どちらも空でよい)。
    /// </summary>
    public static string Save(string path, ReadOnlySpan<double> ppq, ReadOnlySpan<int> raw,
        ReadOnlySpan<int> sysExStart, ReadOnlySpan<int> sysExLength, ReadOnlySpan<byte> sysExBytes, double tempo, int ticksPerQuarter)
    {
        var events = new MidiEventCollection(1, ticksPerQuarter);
        events.AddEvent(new TempoEvent((int)Math.Round(60_000_000.0 / Math.Max(tempo, 1)), 0), 0);
        var track = events.AddTrack();
        for (int i = 0; i < ppq.Length; i++)
        {
            var time = (long)Math.Round(ppq[i] * ticksPerQuarter);
            var length = i < sysExLength.Length ? sysExLength[i] : 0;
            if (length > 0)
            {
                var body = sysExBytes.Slice(sysExStart[i], length);
                // SysexEvent は、F0 と F7 を除いた中身を受け取る (F7 で終わらない分割の SysEx は、終わりを削らない)
                var end = Math.Max(1, body[^1] == 0xF7 ? body.Length - 1 : body.Length);
                track.Add(new SysexEvent(time, body[1..end].ToArray()));
                continue;
            }
            var e = MidiEvent.FromRawMessage(raw[i]);
            e.AbsoluteTime = time;
            track.Add(e);
        }
        events.PrepareForExport();

        var directory = System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(path)) ?? ".";
        Directory.CreateDirectory(directory);
        var name = System.IO.Path.GetFileNameWithoutExtension(path);
        var extension = System.IO.Path.GetExtension(path);
        // MIDI ファイル以外の拡張子 (.bat や .hta など) では書かない。プロジェクトのファイルに書かれた保存先で、実行できる種類のファイルを作らないため
        if (!extension.Equals(".mid", StringComparison.OrdinalIgnoreCase) && !extension.Equals(".midi", StringComparison.OrdinalIgnoreCase)) extension = ".mid";
        for (int n = 1; ; n++)
        {
            var candidate = System.IO.Path.Combine(directory, n == 1 ? name + extension : $"{name} ({n}){extension}");
            try
            {
                using var stream = new FileStream(candidate, FileMode.CreateNew, FileAccess.Write);
                MidiFile.Export(stream, events);
                return candidate;
            }
            catch (IOException) when (File.Exists(candidate))
            {
                // すでにあるので、次の番号へ
            }
        }
    }
}
