// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Text.Json.Nodes;
using Tumiki.Audio.Engine;
using Tumiki.Core.Graph;
using Tumiki.Audio.Resources;

namespace Tumiki.Audio.Nodes;

/// <summary>
/// MIDI ファイルの再生。ファイルは別のスレッドで読み込み、トランスポートの位置に合わせて MIDI を出す
/// (トランスポートに合わせない設定では、エンジンが動いている間、先頭から進み続ける)。
/// 拍の位置 (ppq) で進めるので、ファイルのテンポは、既定では使わず、画面のテンポで進める。設定で「画面のテンポをファイルに合わせる」を選ぶと、
/// ファイルのテンポの表を、画面のテンポへ反映する (<see cref="TempoFor"/>。書き込みは、トランスポートを決める前のタップがする)。
/// ループは、ファイルの長さを拍の区切りまで切り上げた長さで繰り返す。
/// 位置が飛んだり、止まったり、ループで戻ったときは、鳴らしたままのノートに、ノートオフを送る。
/// </summary>
public sealed class MidiFilePlayerNode : IAudioNode, IPanicAwareNode, ILargeMemoryNode
{
    public const string TypeId = "util.midiplayer";

    readonly string _path;
    bool _loop;
    bool _followTransport;
    bool _applyTempo;
    MidiSequence? _sequence;
    readonly BackgroundFileLoader _loader = new();
    string _status = Strings.File_NoFileSelected;
    readonly string? _blockedReason;
    int _panic;

    // オーディオスレッドだけが使う状態
    int _sampleRate = 48000;
    bool _hasPosition;
    double _expectedLocal; // 前のブロックの終わりの、ファイルの中の位置
    int _nextIndex; // 次に出すイベントの番号
    double _lastEndPpq; // 前のブロックの終わりの、トランスポートの位置
    double _freePpq;
    readonly bool[] _sounding = new bool[16 * 128];
    int _soundingCount;

    public MidiFilePlayerNode(JsonObject settings)
    {
        _path = FileNodeSettings.GetPath(settings);
        _blockedReason = FileNodeSettings.BlockedReason(settings);
        if (_blockedReason is not null) _status = _blockedReason;
        Apply(settings);
        StartLoad();
    }

    public IReadOnlyList<PortInfo> Ports { get; } = [PortInfo.MidiOut("midi", "MIDI")];

    public string Status => Volatile.Read(ref _status);

    /// <summary>画面のテンポを、ファイルのテンポに合わせる設定か。</summary>
    public bool ApplyTempo => Volatile.Read(ref _applyTempo);

    /// <summary>ファイルにテンポの指定があるか (読み込みが終わっていて、表が空でない)。</summary>
    public bool HasTempoMap => Volatile.Read(ref _sequence) is { TempoPpq.Length: > 0 };

    /// <summary>
    /// 次のブロックの先頭の位置での、ファイルのテンポ (BPM)。反映しない設定、読み込み前、ファイルにテンポがないときは null。
    /// トランスポートを決める前に、オーディオスレッドから呼ばれる (<see cref="Tumiki.Audio.Session.MidiFileTempoTap"/>)。
    /// </summary>
    public double? TempoFor(Transport transport)
    {
        var sequence = Volatile.Read(ref _sequence);
        if (sequence == null || sequence.Count == 0 || !ApplyTempo) return null;
        var position = Volatile.Read(ref _followTransport) ? transport.PositionPpq : _freePpq;
        if (Volatile.Read(ref _loop)) position %= sequence.LoopLengthPpq;
        return sequence.TempoAt(position);
    }

    void Apply(JsonObject settings)
    {
        Volatile.Write(ref _loop, FileNodeSettings.GetBool(settings, "loop", false));
        Volatile.Write(ref _followTransport, FileNodeSettings.GetBool(settings, "followTransport", true));
        Volatile.Write(ref _applyTempo, FileNodeSettings.GetBool(settings, "applyTempo", false));
    }

    public bool TryApplySettings(JsonObject settings)
    {
        // ファイルが変わったら、作り直して読み込む。読まない理由が変わったときも (空から URL に変えたなど。状態欄の文言を作り直すため)
        if (FileNodeSettings.GetPath(settings) != _path || FileNodeSettings.BlockedReason(settings) != _blockedReason) return false;
        Apply(settings);
        return true;
    }

    void StartLoad()
    {
        if (_path.Length == 0) return;
        _ = _loader.Start(
            () => Volatile.Write(ref _status, Strings.File_Loading),
            token => MidiSequence.Load(_path, token), // ノードを消したら、解析を途中で止める
            sequence =>
            {
                Volatile.Write(ref _sequence, sequence);
                Volatile.Write(ref _status, string.Format(Strings.MidiFile_Summary, sequence.Count, sequence.LengthPpq / 4));
            },
            error => Volatile.Write(ref _status, string.Format(Strings.File_CannotLoad, error.Message)));
    }

    public void Prepare(EngineFormat format)
    {
        _sampleRate = format.SampleRate;
        _hasPosition = false;
        _freePpq = 0;
        Array.Clear(_sounding);
        _soundingCount = 0;
    }

    /// <summary>鳴らしたままのノートを止める (次のブロックの先頭で)。</summary>
    public void Panic() => Interlocked.Exchange(ref _panic, 1);

    public void Process(ProcessContext context)
    {
        var midi = context.MidiOutputs[0];
        if (Interlocked.Exchange(ref _panic, 0) != 0)
        {
            ReleaseAll(midi, 0);
            _hasPosition = false;
        }
        var sequence = Volatile.Read(ref _sequence);
        if (sequence == null || sequence.Count == 0) return;

        var frames = context.Frames;
        var transport = context.Transport;
        var perSample = transport.Tempo / 60.0 / _sampleRate;
        var follow = Volatile.Read(ref _followTransport);
        double startPpq;
        if (follow)
        {
            if (!transport.IsPlaying)
            {
                if (_hasPosition) ReleaseAll(midi, 0);
                _hasPosition = false;
                return;
            }
            startPpq = transport.PositionPpq;
        }
        else
        {
            startPpq = _freePpq;
            _freePpq += frames * perSample;
        }

        var loop = Volatile.Read(ref _loop);
        var loopLength = sequence.LoopLengthPpq;
        double local;
        int index;
        if (_hasPosition && Math.Abs(startPpq - _lastEndPpq) <= 2 * perSample)
        {
            // 続き。前のブロックの終わりの位置と、次のイベントの番号から始める (境目のイベントを、落とさず、重ねない)
            local = _expectedLocal;
            index = _nextIndex;
        }
        else
        {
            if (_hasPosition) ReleaseAll(midi, 0); // 位置が飛んだ
            local = loop ? startPpq % loopLength : startPpq;
            index = sequence.LowerBound(local);
        }

        var done = 0;
        while (done < frames)
        {
            var remaining = frames - done;
            var segmentEnd = local + remaining * perSample;
            var wraps = loop && segmentEnd >= loopLength;
            var limit = wraps ? loopLength : double.PositiveInfinity;
            // 出すかどうかは、サンプル位置で決める (拍がブロックの境目ちょうどに来ても、1 サンプル早く出さない)
            for (; index < sequence.Count && sequence.Ppq[index] < limit; index++)
            {
                var relative = (int)Math.Round((sequence.Ppq[index] - local) / perSample);
                if (relative >= remaining && !wraps) break;
                Emit(midi, sequence, index, done + Math.Clamp(relative, 0, remaining - 1));
            }
            if (!wraps)
            {
                local = segmentEnd;
                break;
            }
            var used = Math.Clamp((int)Math.Ceiling((loopLength - local) / perSample), 1, remaining);
            done += used;
            ReleaseAll(midi, Math.Min(done, frames - 1)); // ループの終わりをまたぐノートを止める
            local = 0;
            index = 0;
        }
        _expectedLocal = local;
        _nextIndex = index;
        _lastEndPpq = startPpq + frames * perSample;
        _hasPosition = true;
    }

    void Emit(MidiBuffer midi, MidiSequence sequence, int index, int offset)
    {
        if (sequence.SysEx[index] >= 0)
        {
            midi.AddSysEx(offset, sequence.SysExTable[sequence.SysEx[index]]);
            return;
        }
        var message = MidiMessage.FromRaw(offset, sequence.Raw[index]);
        if (midi.Add(message)) Track(message);
    }

    void Track(in MidiMessage m)
    {
        var command = m.Status & 0xF0;
        if (command != 0x80 && command != 0x90) return;
        var slot = (m.Status & 0x0F) * 128 + (m.Data1 & 0x7F);
        var on = command == 0x90 && m.Data2 > 0;
        if (_sounding[slot] == on) return;
        _sounding[slot] = on;
        _soundingCount += on ? 1 : -1;
    }

    void ReleaseAll(MidiBuffer midi, int offset)
    {
        if (_soundingCount == 0) return;
        for (int slot = 0; slot < _sounding.Length; slot++)
        {
            if (!_sounding[slot]) continue;
            midi.Add(new MidiMessage(offset, (byte)(0x80 | (slot / 128)), (byte)(slot % 128), 0));
            _sounding[slot] = false;
        }
        _soundingCount = 0;
    }

    public void Dispose()
    {
        _loader.Dispose();
        Volatile.Write(ref _sequence, null);
    }
}
