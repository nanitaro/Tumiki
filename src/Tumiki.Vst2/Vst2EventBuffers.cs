// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Runtime.InteropServices;
using Tumiki.Vst2.Interop;

namespace Tumiki.Vst2;

/// <summary>プラグインへ渡す MIDI と SysEx の固定バッファ。イベントの並びと本体の寿命を一緒に管理する。</summary>
internal sealed unsafe class Vst2EventBuffers : IDisposable
{
    public const int MaxEvents = 1024;
    const int MaxSysEx = 64;
    const int SysExPoolBytes = 64 * 1024;
    bool _disposed;

    // ホスト→プラグインのイベント用バッファ (あらかじめ確保して使い回す)
    readonly VstMidiEvent* _midiEvents;
    readonly VstEvents* _events;
    int _pendingEvents;

    // SysEx のイベントと本体 (VstMidiSysExEvent は、短いメッセージのイベントより大きいので、別に確保する)
    readonly VstMidiSysExEvent* _sysExEvents;
    readonly byte* _sysExPool;
    int _sysExCount;
    int _sysExUsed;

    public Vst2EventBuffers()
    {
        _midiEvents = (VstMidiEvent*)NativeMemory.AllocZeroed((nuint)(sizeof(VstMidiEvent) * MaxEvents));
        _events = (VstEvents*)NativeMemory.AllocZeroed((nuint)VstEvents.SizeFor(MaxEvents));
        _sysExEvents = (VstMidiSysExEvent*)NativeMemory.AllocZeroed((nuint)(sizeof(VstMidiSysExEvent) * MaxSysEx));
        _sysExPool = (byte*)NativeMemory.AllocZeroed(SysExPoolBytes);
    }

    /// <summary>次の Process で渡す MIDI メッセージを積む (オーディオスレッド用、メモリ確保なし)。</summary>
    public bool EnqueueMidi(int offset, byte status, byte data1, byte data2)
    {
        if (_pendingEvents >= MaxEvents) return false;
        var e = &_midiEvents[_pendingEvents];
        *e = default;
        e->Type = VstEventType.Midi;
        e->Size = sizeof(VstMidiEvent) - 8;
        e->Offset = offset;
        e->Data[0] = status;
        e->Data[1] = data1;
        e->Data[2] = data2;
        _events->Events[_pendingEvents] = (VstEvent*)e;
        _pendingEvents++;
        return true;
    }

    /// <summary>
    /// 次の Process で渡す SysEx を積む (オーディオスレッド用、メモリ確保なし)。data は F0 から F7 までのすべて。
    /// 数や大きさが上限を超えるときは積まずに false を返す。
    /// </summary>
    public bool EnqueueSysEx(int offset, ReadOnlySpan<byte> data)
    {
        if (data.Length == 0 || _pendingEvents >= MaxEvents || _sysExCount >= MaxSysEx || _sysExUsed + data.Length > SysExPoolBytes) return false;
        var body = _sysExPool + _sysExUsed;
        data.CopyTo(new Span<byte>(body, data.Length));
        var e = &_sysExEvents[_sysExCount];
        *e = default;
        e->Type = VstEventType.MidiSysEx;
        e->Size = sizeof(VstMidiSysExEvent) - 8;
        e->Offset = offset;
        e->DataSize = data.Length;
        e->Data = body;
        _events->Events[_pendingEvents] = (VstEvent*)e;
        _pendingEvents++;
        _sysExCount++;
        _sysExUsed += data.Length;
        return true;
    }

    /// <summary>次の Process に積んである、プラグインへのイベントの数 (テスト用)。</summary>
    public int PendingEventCount => _pendingEvents;

    /// <summary>積んであるイベントの中身を、積んだ順に調べる (テスト用)。SysEx なら本体、短いメッセージなら 3 バイト。</summary>
    public List<(VstEventType Type, int Offset, byte[] Data)> PendingEvents()
    {
        var list = new List<(VstEventType, int, byte[])>();
        for (int i = 0; i < _pendingEvents; i++)
        {
            var e = _events->Events[i];
            if (e->Type == VstEventType.MidiSysEx)
            {
                var s = (VstMidiSysExEvent*)e;
                list.Add((e->Type, e->Offset, new ReadOnlySpan<byte>(s->Data, s->DataSize).ToArray()));
            }
            else
            {
                var m = (VstMidiEvent*)e;
                list.Add((e->Type, e->Offset, [m->Data[0], m->Data[1], m->Data[2]]));
            }
        }
        return list;
    }

    public VstEvents* Prepare()
    {
        _events->Count = _pendingEvents;
        return _events;
    }

    public void Clear()
    {
        _pendingEvents = 0;
        _sysExCount = 0;
        _sysExUsed = 0;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        NativeMemory.Free(_midiEvents);
        NativeMemory.Free(_sysExEvents);
        NativeMemory.Free(_sysExPool);
        NativeMemory.Free(_events);
    }
}
