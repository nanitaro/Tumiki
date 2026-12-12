// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Diagnostics;
using NAudio.Midi;
using Tumiki.Audio.Diagnostics;
using Tumiki.Audio.Engine;
using Tumiki.Core.Devices;
using MidiMessage = Tumiki.Audio.Engine.MidiMessage;

namespace Tumiki.Audio.Devices;

/// <summary>
/// MIDI 入力デバイス。届いたメッセージを時刻付きでためておき、ブロックの始めに取り出す。
/// 受信時刻を音声の連続サンプル位置へ変換し、予定されたブロックまで保持する。
/// SysEx (GM / GS / XG のリセットなど) も、短いメッセージと同じキューに入れて、順序を保つ。
/// </summary>
internal sealed class MidiInputDevice : IDisposable
{
    const int QueueCapacity = 4096;
    const int SysExRingBytes = 256 * 1024;
    const int MaxSysExBytes = 64 * 1024;

    /// <summary>キューの 1 件。SysExLength が 0 でなければ SysEx で、本体は SysExRing の SysExStart から。</summary>
    readonly record struct Entry(long Ticks, int Raw, long SysExStart, int SysExLength);

    readonly IMidiInput _input;
    readonly Func<long> _timestamp;
    readonly Entry[] _queue = new Entry[QueueCapacity];
    readonly SysExRing _sysExRing = new(SysExRingBytes);
    readonly SysExAssembler _assembler = new(MaxSysExBytes);
    readonly object _writeLock = new();
    long _write;
    long _read;
    long _lastQueuedTicks;
    long _overflows;

    public MidiInputDevice(MidiDeviceRef deviceRef) : this(deviceRef, CreateInput(deviceRef))
    {
    }

    /// <summary>入力を渡して作る (テスト用に、本物のデバイスでなくてもよい)。</summary>
    internal MidiInputDevice(MidiDeviceRef deviceRef, IMidiInput input, Func<long>? timestamp = null)
    {
        Ref = deviceRef;
        _input = input;
        _timestamp = timestamp ?? Stopwatch.GetTimestamp;
        _input.MessageReceived += OnMessage;
        _input.SysexMessageReceived += OnSysEx;
    }

    static IMidiInput CreateInput(MidiDeviceRef deviceRef)
    {
        switch (deviceRef.Api)
        {
            case MidiApi.WinMM:
            {
                var input = new MidiIn(MidiDeviceCatalog.FindWinMMInput(deviceRef));
                // 長い SysEx は、受信バッファごとに分けて届く。続けて来ても取りこぼさないよう、多めに用意する
                input.SysexBufferCount = 16;
                input.SysexBufferSize = 8192;
                return input;
            }
            case MidiApi.WinRT:
                return Task.Run(() => WinRTMidiIn.CreateAsync(deviceRef.Id)).GetAwaiter().GetResult();
            default:
                throw new NotSupportedException(deviceRef.Api.ToString());
        }
    }

    public MidiDeviceRef Ref { get; }

    /// <summary>今のブロックで届いたメッセージ。入力ノードが読む。</summary>
    public MidiBuffer Block { get; } = new();

    public AudioDiagnosticSource? Diagnostics { get; set; }

    bool _lowLatency;

    /// <summary>
    /// 低遅延にするか。低遅延では、届いたメッセージを、次に作るブロックの先頭に届いた順で置く。
    /// 早く鳴る代わりに、タイミングが最大でコールバックの間隔ぶん揺れる。動作中に画面スレッドから変えてよい。
    /// </summary>
    public bool LowLatency
    {
        get => Volatile.Read(ref _lowLatency);
        set => Volatile.Write(ref _lowLatency, value);
    }

    /// <summary>あふれて捨てたメッセージの数 (SysEx を含む)。</summary>
    public long Overflows => Interlocked.Read(ref _overflows);

    /// <summary>これまでに受け取った SysEx の数 (診断用)。</summary>
    public long SysExReceived { get; private set; }

    void OnMessage(object? sender, MidiInMessageEventArgs e)
    {
        var ticks = _timestamp();
        // WinRT はスレッドプールの別々のスレッドから呼ばれることがあるので、書き手どうしだけロックする
        lock (_writeLock) Enqueue(new Entry(ticks, e.RawMessage, 0, 0));
    }

    /// <summary>
    /// SysEx の本体 (または、その一部) が届いた。WinMM は、長い SysEx を、受信バッファの大きさで分けて渡すので、
    /// 末尾の F7 が来るまでためて 1 つにする。WinRT は、まとめて届く。先頭が F0 でなければ足す。
    /// </summary>
    void OnSysEx(object? sender, MidiInSysexMessageEventArgs e)
    {
        var ticks = _timestamp();
        var data = e.SysexBytes;
        if (data == null || data.Length == 0) return;
        lock (_writeLock)
        {
            var result = _assembler.Append(data, out var message);
            if (result == SysExAssemblyResult.Overflow)
            {
                ReportOverflow();
                return;
            }
            if (result != SysExAssemblyResult.Complete) return;
            var length = message.Length;
            SysExReceived++;

            // 先にキューの空きを確かめ、格納できないSysExで本体用リングの空きを使い切らないようにする。
            if (_write - Volatile.Read(ref _read) >= QueueCapacity)
            {
                ReportOverflow();
                return;
            }

            var start = _sysExRing.TryWrite(message);
            if (start < 0)
            {
                ReportOverflow();
                return;
            }
            Enqueue(new Entry(ticks, 0, start, length));
        }
    }

    void Enqueue(in Entry entry)
    {
        if (_write - Volatile.Read(ref _read) >= QueueCapacity)
        {
            ReportOverflow();
            return;
        }
        // WinRTの並行コールバックでも、先頭に未来のイベントがあるため古いイベントが取り残されないようにする。
        var ticks = Math.Max(entry.Ticks, _lastQueuedTicks);
        _lastQueuedTicks = ticks;
        _queue[_write % QueueCapacity] = entry with { Ticks = ticks };
        Volatile.Write(ref _write, _write + 1);
    }

    void ReportOverflow()
    {
        Interlocked.Increment(ref _overflows);
        Diagnostics?.Record(AudioDiagnosticKind.MidiOverflow);
    }

    /// <summary>
    /// 今回生成する音声範囲に入るMIDIだけを取り出す。将来のイベントはキューに残す。
    /// 低遅延のときは、届いているものを全部、ブロックの先頭に置く (遅れとしては数えない)。
    /// </summary>
    public void Drain(int frames, long blockStartSample, MidiRenderClock clock)
    {
        Block.Clear();
        var lowLatency = LowLatency;
        var write = Volatile.Read(ref _write);
        var read = _read;
        while (read < write)
        {
            var entry = _queue[read % QueueCapacity];
            var offset = 0;
            if (!lowLatency)
            {
                var targetSample = clock.SampleAt(entry.Ticks);
                if (targetSample >= blockStartSample + frames) break;
                if (targetSample < blockStartSample - clock.LateToleranceFrames)
                    Diagnostics?.Record(AudioDiagnosticKind.MidiLate, (int)Math.Min(int.MaxValue, blockStartSample - targetSample));
                offset = (int)Math.Max(0, targetSample - blockStartSample);
            }
            bool added;
            if (entry.SysExLength > 0)
            {
                added = Block.AddSysEx(offset, _sysExRing.Peek(entry.SysExStart, entry.SysExLength));
                _sysExRing.Release(entry.SysExStart, entry.SysExLength);
            }
            else
            {
                added = Block.Add(MidiMessage.FromRaw(offset, entry.Raw));
            }
            if (!added) ReportOverflow();
            read++;
        }
        Volatile.Write(ref _read, read);
    }

    public void Start() => _input.Start();

    public void Dispose()
    {
        try { _input.Stop(); } catch { }
        _input.MessageReceived -= OnMessage;
        _input.SysexMessageReceived -= OnSysEx;
        _input.Dispose();
    }
}
