// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Diagnostics;
using NAudio.Midi;
using Tumiki.Audio.Diagnostics;
using Tumiki.Audio.Engine;
using Tumiki.Core.Devices;
using MidiMessage = Tumiki.Audio.Engine.MidiMessage;

namespace Tumiki.Audio.Devices;

/// <summary>MIDI 出力デバイス。サンプル位置から求めた予定時刻に送信する。SysEx も同じ予約キューで順序を保つ。</summary>
internal sealed class MidiOutputDevice : IDisposable
{
    const int QueueCapacity = 4096;
    const int SysExRingBytes = 256 * 1024;

    /// <summary>キューの 1 件。SysExLength が 0 でなければ SysEx で、本体は SysExRing の SysExStart から。</summary>
    readonly record struct Entry(long DueTimestamp, int Raw, long SysExStart, int SysExLength);

    readonly IMidiOutput _output;
    readonly IMidiSendClock _sendClock;
    readonly Entry[] _queue = new Entry[QueueCapacity];
    readonly SysExRing _sysExRing = new(SysExRingBytes);
    long _write;
    long _read;
    readonly AutoResetEvent _signal = new(false);
    readonly Thread _thread;
    volatile bool _stopping;
    bool _started;
    int _disposed;
    int _sampleRate;
    ushort _soundingChannels;
    long _overflows;
    int _panic;

    public MidiOutputDevice(MidiDeviceRef deviceRef) : this(deviceRef, CreateOutput(deviceRef))
    {
    }

    /// <summary>出力を渡して作る (テスト用に、本物のデバイスでなくてもよい)。</summary>
    internal MidiOutputDevice(MidiDeviceRef deviceRef, IMidiOutput output, IMidiSendClock? sendClock = null)
    {
        Ref = deviceRef;
        _output = output;
        try { _sendClock = sendClock ?? new MidiSendClock(); }
        catch { output.Dispose(); throw; }
        _thread = new Thread(SendLoop) { IsBackground = true, Name = $"MIDI 出力: {deviceRef.Name}", Priority = ThreadPriority.AboveNormal };
    }

    static IMidiOutput CreateOutput(MidiDeviceRef deviceRef) => deviceRef.Api switch
    {
        MidiApi.WinMM => new MidiOut(MidiDeviceCatalog.FindWinMMOutput(deviceRef)),
        MidiApi.WinRT => Task.Run(() => WinRTMidiOut.CreateAsync(deviceRef.Id)).GetAwaiter().GetResult(),
        _ => throw new NotSupportedException(deviceRef.Api.ToString()),
    };

    public MidiDeviceRef Ref { get; }

    /// <summary>今のブロックで送るメッセージ。出力ノードが足し込む。</summary>
    public MidiBuffer Block { get; } = new();

    public long Overflows => Interlocked.Read(ref _overflows);

    public AudioDiagnosticSource? Diagnostics { get; set; }

    public string? Error { get; private set; }

    public void Start()
    {
        _thread.Start();
        _started = true;
    }

    /// <summary>ブロックの終わりに呼ぶ (オーディオスレッド)。</summary>
    public void Flush(long blockStartSample, MidiRenderClock clock)
    {
        if (_stopping || Block.Count == 0) return;
        _sampleRate = clock.SampleRate;
        Block.SortByOffset();
        var write = _write;
        foreach (ref readonly var m in Block.Messages)
        {
            if (write - Volatile.Read(ref _read) >= QueueCapacity)
            {
                ReportOverflow();
                continue;
            }
            if (m.IsSysEx)
            {
                var data = Block.GetSysEx(m);
                var start = _sysExRing.TryWrite(data);
                if (start < 0)
                {
                    ReportOverflow();
                    continue;
                }
                _queue[write % QueueCapacity] = new Entry(clock.TimestampAt(blockStartSample + m.Offset), 0, start, data.Length);
            }
            else
            {
                _queue[write % QueueCapacity] = new Entry(clock.TimestampAt(blockStartSample + m.Offset), m.Raw, 0, 0);
            }
            write++;
        }
        Volatile.Write(ref _write, write);
        Block.Clear();
        _signal.Set();
    }

    void SendLoop()
    {
        try
        {
            while (!_stopping)
            {
                if (Interlocked.Exchange(ref _panic, 0) == 1) SendPanic();
                if (_read >= Volatile.Read(ref _write))
                {
                    _signal.WaitOne();
                    continue;
                }
                var entry = _queue[_read % QueueCapacity];
                if (_sendClock.Timestamp < entry.DueTimestamp)
                {
                    _sendClock.WaitUntil(entry.DueTimestamp, _signal);
                    continue;
                }
                if (_stopping) break;
                Send(entry);
                Volatile.Write(ref _read, _read + 1);
            }
        }
        catch (Exception ex) { Error = ex.Message; }
        finally
        {
            // 未来のノートオンは破棄し、すでに鳴らしたチャンネルの音だけ止める。
            // ペダルが踏まれたままだと次の再開でも音が伸びるので、プラグインの停止と同じくサステインも離す。
            for (int channel = 0; channel < 16; channel++)
                if ((_soundingChannels & (1 << channel)) != 0)
                    try
                    {
                        _output.Send((0xB0 | channel) | (64 << 8));  // Sustain Off
                        _output.Send((0xB0 | channel) | (120 << 8)); // All Sound Off
                        _output.Send((0xB0 | channel) | (123 << 8)); // All Notes Off
                    }
                    catch (Exception ex) { Error = ex.Message; }
        }
    }

    void ReportOverflow()
    {
        Interlocked.Increment(ref _overflows);
        Diagnostics?.Record(AudioDiagnosticKind.MidiOverflow);
    }

    /// <summary>
    /// パニックを頼む (どのスレッドからでもよい)。送信スレッドが、まだ送っていない予約をすべて捨ててから、
    /// 全チャンネルに音を止める CC を送る (予約済みのノートオンが、あとから鳴らないように)。
    /// </summary>
    public void RequestPanic()
    {
        if (_stopping || Volatile.Read(ref _disposed) != 0) return;
        Volatile.Write(ref _panic, 1);
        _signal.Set();
    }

    /// <summary>送信スレッドで呼ぶ。予約を捨てて、16 チャンネルすべてにサステインの解除・オールサウンドオフ・オールノートオフを送る。</summary>
    void SendPanic()
    {
        var write = Volatile.Read(ref _write);
        for (var i = _read; i < write; i++)
        {
            var entry = _queue[i % QueueCapacity];
            if (entry.SysExLength > 0) _sysExRing.Release(entry.SysExStart, entry.SysExLength);
        }
        Volatile.Write(ref _read, write);
        for (int channel = 0; channel < 16; channel++)
        {
            try
            {
                _output.Send((0xB0 | channel) | (64 << 8));  // Sustain Off
                _output.Send((0xB0 | channel) | (120 << 8)); // All Sound Off
                _output.Send((0xB0 | channel) | (123 << 8)); // All Notes Off
            }
            catch (Exception ex) { Error = ex.Message; }
        }
        _soundingChannels = 0;
    }

    void Send(Entry entry)
    {
        try
        {
            long lateTicks = _sendClock.Timestamp - entry.DueTimestamp;
            // 微小な起床の揺らぎは除外し、1 ms以上の送信遅れを診断する。
            if (lateTicks >= Stopwatch.Frequency / 1000)
                Diagnostics?.Record(AudioDiagnosticKind.MidiLate,
                    (int)Math.Min(int.MaxValue, lateTicks * (double)_sampleRate / Stopwatch.Frequency));
            if (entry.SysExLength > 0)
            {
                var bytes = _sysExRing.Peek(entry.SysExStart, entry.SysExLength).ToArray();
                _sysExRing.Release(entry.SysExStart, entry.SysExLength);
                _output.SendBuffer(bytes);
            }
            else
            {
                _output.Send(entry.Raw);
                if ((entry.Raw & 0xF0) == 0x90 && ((entry.Raw >> 16) & 0x7F) != 0)
                    _soundingChannels |= (ushort)(1 << (entry.Raw & 0x0F));
            }
        }
        catch (Exception ex) { Error = ex.Message; }
    }

    public void Stop()
    {
        _stopping = true;
        _signal.Set();
        if (_started) _thread.Join();
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        Stop();
        try { _output.Dispose(); }
        finally
        {
            _signal.Dispose();
            _sendClock.Dispose();
        }
    }
}
