// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Text.Json.Nodes;
using Tumiki.Audio.Engine;
using Tumiki.Core.Graph;
using Tumiki.Audio.Resources;

namespace Tumiki.Audio.Nodes;

/// <summary>
/// MIDI ファイルへの録音。「録音する」を入れている間だけ録り (トランスポートに合わせる設定では、再生中だけ)、
/// 切ったとき・エンジンが止まったとき・ノードを外したときに、標準 MIDI ファイル (形式 1、分解能は設定で、既定は 480) へ書く。
/// すでにあるファイルは上書きせず、名前に番号を付けた新しいファイルへ書く。テンポは、録り始めたときの画面のテンポを 1 つ書く。
/// 録れるのは、チャンネルのメッセージと SysEx。クロックや再生・停止などのシステムメッセージは録らない
/// (標準 MIDI ファイルにはそのままでは書けず、多くのソフトは読むときに捨てるため)。
/// </summary>
public sealed class MidiFileRecorderNode : IAudioNode, IEngineStopAwareNode
{
    public const string TypeId = "util.midirecorder";

    /// <summary>1 回の録音で録れるイベントの数の上限 (収まらないものは捨てる)。</summary>
    public const int Capacity = 1 << 18;

    /// <summary>1 回の録音で録れる SysEx の本体の合計バイト数 (F0 と F7 を含む。収まらないものは捨てる)。</summary>
    public const int SysExCapacityBytes = 1 << 20;

    readonly double[] _ppq = new double[Capacity];
    readonly int[] _raw = new int[Capacity];
    // SysEx なら、本体の _sysExBytes の中の位置と長さ (チャンネルのメッセージは長さ 0)。オーディオスレッドで確保しないよう、先に持つ
    readonly int[] _sysExStart = new int[Capacity];
    readonly int[] _sysExLength = new int[Capacity];
    readonly byte[] _sysExBytes = new byte[SysExCapacityBytes];
    int _sysExUsed;
    readonly object _lock = new();
    string _path = "";
    bool _followTransport;
    int _armed;
    int _count;
    long _dropped;
    double _tempo = 120;
    bool _tempoKnown;
    double _freePpq;
    int _sampleRate = 48000;
    string _takePath = "";
    int _resolution = DefaultResolution;
    int _takeResolution = DefaultResolution;
    string _lastResult = ""; // 書いたあと・書けなかったときの結果 (録音をオンにしたら消す)
    int _running; // エンジンが動いているか (Prepare で 1、止まったら 0)
    int _capturing; // 最後のブロックで録ったか (オーディオスレッドが書く)
    long _capturedFrames; // このテイクで録ったフレーム数 (オーディオスレッドが書く)

    /// <summary>選べる分解能 (4 分音符あたりの ticks)。</summary>
    public static IReadOnlyList<int> Resolutions { get; } = [96, 120, 480, 960, 1920];

    public const int DefaultResolution = 480;

    /// <summary>設定の値を、選べる分解能に直す (ない・ほかの値なら既定)。</summary>
    public static int NormalizeResolution(int value) => Resolutions.Contains(value) ? value : DefaultResolution;

    /// <summary>設定の整数を読む (メモリ上の整数の JsonValue は、GetDouble では読めないので、整数としても試す)。</summary>
    static int ReadResolution(JsonObject settings) =>
        settings["ticksPerQuarter"] is JsonValue value
            ? value.TryGetValue<int>(out var whole) ? whole : value.TryGetValue<double>(out var real) ? (int)real : DefaultResolution
            : DefaultResolution;

    public MidiFileRecorderNode(JsonObject settings)
    {
        Ports = [PortInfo.MidiIn("midi", "MIDI")];
        _path = FileNodeSettings.GetPath(settings);
        Apply(settings);
    }

    public IReadOnlyList<PortInfo> Ports { get; }

    /// <summary>
    /// 録っているか (録音がオンで、エンジンが動いていて、いま時間が進んでいる)。「トランスポートに合わせる」ときは、再生中だけ。
    /// 「合わせない」ときは、エンジンが動いているあいだずっと。
    /// </summary>
    public bool IsRecordingNow =>
        Volatile.Read(ref _armed) != 0 && Volatile.Read(ref _running) != 0
        && (Volatile.Read(ref _capturing) != 0 || !Volatile.Read(ref _followTransport));

    /// <summary>
    /// 状態の説明。実際の挙動 (録っているか) から、読むたびに作る (オーディオスレッドは文字列を作らず、印だけを書く)。
    /// 「録音中」は、実際に録っている (時間が進んでいる) ときだけ。録音をオンにしただけで、まだ録っていないときは「待機中」。
    /// </summary>
    public string Status
    {
        get
        {
            if (Volatile.Read(ref _armed) == 0)
            {
                var result = Volatile.Read(ref _lastResult);
                return result.Length > 0 ? result : Strings.File_Stopped;
            }
            var follow = Volatile.Read(ref _followTransport);
            if (Volatile.Read(ref _running) == 0)
            {
                var waiting = follow ? Strings.MidiFile_WaitingEngineTransport : Strings.MidiFile_WaitingEngine;
                // エンジンを止めたときに書いた結果があれば、それも見せる
                var written = Volatile.Read(ref _lastResult);
                return written.Length > 0 ? $"{written} / {waiting}" : waiting;
            }
            if (!IsRecordingNow) return Strings.MidiFile_WaitingTransport;
            var seconds = (int)(Volatile.Read(ref _capturedFrames) / Math.Max(1, _sampleRate));
            var time = $"{seconds / 60}:{seconds % 60:00}";
            var count = Volatile.Read(ref _count);
            return count == 0 ? string.Format(Strings.MidiFile_RecordingWaiting, time) : string.Format(Strings.MidiFile_RecordingCount, time, count);
        }
    }

    /// <summary>最後に書いたファイル。まだなければ空。</summary>
    public string LastFile { get; private set; } = "";

    void Apply(JsonObject settings)
    {
        Volatile.Write(ref _followTransport, FileNodeSettings.GetBool(settings, "followTransport", true));
        var path = FileNodeSettings.GetPath(settings);
        var armed = FileNodeSettings.GetBool(settings, "armed", false);
        lock (_lock)
        {
            var was = Volatile.Read(ref _armed) != 0;
            _path = path;
            _resolution = NormalizeResolution(ReadResolution(settings));
            if (armed && !was)
            {
                if (path.Length == 0)
                {
                    Volatile.Write(ref _lastResult, FileNodeSettings.IsPathBlocked(settings) ? FileNodeSettings.BlockedMessage(settings) : Strings.MidiFile_NoTarget);
                    return;
                }
                _takePath = path;
                _takeResolution = _resolution;
                _count = 0;
                _sysExUsed = 0;
                _dropped = 0;
                _freePpq = 0;
                _tempoKnown = false;
                Volatile.Write(ref _capturedFrames, 0);
                Volatile.Write(ref _capturing, 0);
                Volatile.Write(ref _lastResult, "");
                Volatile.Write(ref _armed, 1);
            }
            else if (!armed && was)
            {
                Volatile.Write(ref _armed, 0);
                SaveTake();
            }
        }
    }

    public bool TryApplySettings(JsonObject settings)
    {
        Apply(settings);
        return true;
    }

    public void Prepare(EngineFormat format)
    {
        _sampleRate = format.SampleRate;
        Volatile.Write(ref _running, 1);
    }

    public void Process(ProcessContext context)
    {
        if (Volatile.Read(ref _armed) == 0) return;
        var frames = context.Frames;
        var transport = context.Transport;
        var perSample = transport.Tempo / 60.0 / _sampleRate;
        double startPpq;
        if (Volatile.Read(ref _followTransport))
        {
            if (!transport.IsPlaying)
            {
                Volatile.Write(ref _capturing, 0);
                return;
            }
            startPpq = transport.PositionPpq;
        }
        else
        {
            startPpq = _freePpq;
            _freePpq += frames * perSample;
        }
        Volatile.Write(ref _capturing, 1);
        Volatile.Write(ref _capturedFrames, _capturedFrames + frames);
        if (!_tempoKnown)
        {
            _tempo = transport.Tempo;
            _tempoKnown = true;
        }

        var count = Volatile.Read(ref _count);
        var input = context.MidiInputs[0];
        foreach (ref readonly var m in input.Messages)
        {
            int length = 0;
            ReadOnlySpan<byte> sysEx = default;
            if (m.IsSysEx)
            {
                sysEx = input.GetSysEx(m);
                length = sysEx.Length;
                if (length == 0) continue;
            }
            else if (m.Status is < 0x80 or >= 0xF0)
            {
                continue; // クロックなどのシステムメッセージは録らない
            }
            if (count >= Capacity || length > SysExCapacityBytes - _sysExUsed)
            {
                _dropped++;
                continue;
            }
            _ppq[count] = startPpq + m.Offset * perSample;
            _raw[count] = m.Raw;
            _sysExStart[count] = _sysExUsed;
            _sysExLength[count] = length;
            if (length > 0)
            {
                sysEx.CopyTo(_sysExBytes.AsSpan(_sysExUsed));
                _sysExUsed += length;
            }
            count++;
        }
        Volatile.Write(ref _count, count);
    }

    /// <summary>録ったものを、ファイルへ書く (録ったものがなければ何もしない)。呼ぶ側が _lock を持つ。</summary>
    void SaveTake(bool announceEmpty = true)
    {
        var count = Volatile.Read(ref _count);
        var sysExUsed = _sysExUsed;
        _count = 0;
        _sysExUsed = 0;
        if (count == 0)
        {
            // エンジンの停止では、録音はオンのまま続くので、「録った内容がない」とは言わない (待機中の表示だけにする)
            Volatile.Write(ref _lastResult, announceEmpty ? Strings.MidiFile_StoppedEmpty : "");
            return;
        }
        try
        {
            var written = MidiFileWriter.Save(_takePath, _ppq.AsSpan(0, count), _raw.AsSpan(0, count),
                _sysExStart.AsSpan(0, count), _sysExLength.AsSpan(0, count), _sysExBytes.AsSpan(0, sysExUsed),
                _tempo, _takeResolution);
            LastFile = written;
            Volatile.Write(ref _lastResult, (_dropped > 0 ? string.Format(Strings.MidiFile_WrittenDropped, System.IO.Path.GetFileName(written), count, _dropped) : string.Format(Strings.MidiFile_Written, System.IO.Path.GetFileName(written), count)));
        }
        catch (Exception ex)
        {
            Volatile.Write(ref _lastResult, string.Format(Strings.MidiFile_CannotWrite, ex.Message));
        }
    }

    /// <summary>標準 MIDI ファイルへ書く。名前がすでにあれば、番号を付けた名前にして、書いたファイルの名前を返す。</summary>
    public static string Save(string path, ReadOnlySpan<double> ppq, ReadOnlySpan<int> raw, double tempo, int ticksPerQuarter = DefaultResolution) =>
        MidiFileWriter.Save(path, ppq, raw, default, default, default, tempo, NormalizeResolution(ticksPerQuarter));

    public void OnEngineStopped()
    {
        Volatile.Write(ref _running, 0);
        Volatile.Write(ref _capturing, 0);
        lock (_lock)
        {
            if (Volatile.Read(ref _armed) == 0) return;
            SaveTake(announceEmpty: false);
            _tempoKnown = false;
            _freePpq = 0;
            Volatile.Write(ref _capturedFrames, 0);
        }
    }

    public void Dispose()
    {
        Volatile.Write(ref _running, 0);
        Volatile.Write(ref _capturing, 0);
        lock (_lock)
        {
            Volatile.Write(ref _armed, 0);
            SaveTake();
        }
    }
}
