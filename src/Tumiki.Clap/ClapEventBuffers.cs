// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Tumiki.Clap.Interop;

namespace Tumiki.Clap;

/// <summary>
/// プラグインへ渡すイベントの一覧 (clap_input_events)。中身はすべて、作るときに確保したネイティブのメモリに置き、
/// オーディオスレッドではメモリを確保しない。プラグインが一覧を読む関数 (size / get) も、ネイティブのメモリだけを見る。
/// </summary>
internal sealed unsafe class ClapInputEventList : IDisposable
{
    public const int MaxEvents = 4096;

    /// <summary>SysEx の本体を写す領域の大きさ。</summary>
    public const int SysExBytes = 64 * 1024;

    // イベント 1 件の領域 (一番大きい param_value が 56 バイト)
    const int Slot = 64;

    [StructLayout(LayoutKind.Sequential)]
    struct State
    {
        public int Count;
        public ClapEventHeader** Items;
    }

    readonly State* _state;
    readonly byte* _slots;
    readonly byte* _sysEx;
    int _sysExUsed;

    public ClapInputEventList()
    {
        _state = (State*)NativeMemory.AllocZeroed((nuint)sizeof(State));
        _state->Items = (ClapEventHeader**)NativeMemory.AllocZeroed((nuint)(MaxEvents * sizeof(nint)));
        _slots = (byte*)NativeMemory.AllocZeroed((nuint)(MaxEvents * Slot));
        _sysEx = (byte*)NativeMemory.AllocZeroed(SysExBytes);
        List = (ClapInputEvents*)NativeMemory.AllocZeroed((nuint)sizeof(ClapInputEvents));
        List->Ctx = _state;
        List->Size = &Size;
        List->Get = &Get;
    }

    public ClapInputEvents* List { get; }

    public int Count => _state->Count;

    public void Clear()
    {
        _state->Count = 0;
        _sysExUsed = 0;
    }

    /// <summary>次のイベントの領域を取る。満杯なら null。</summary>
    T* Next<T>(ClapEventType type, int time) where T : unmanaged
    {
        if (_state->Count >= MaxEvents) return null;
        var slot = _slots + _state->Count * Slot;
        new Span<byte>(slot, Slot).Clear();
        var header = (ClapEventHeader*)slot;
        header->Size = (uint)sizeof(T);
        header->Time = (uint)Math.Max(0, time);
        header->SpaceId = ClapConstants.CoreEventSpaceId;
        header->Type = type;
        header->Flags = ClapEventFlags.IsLive;
        _state->Items[_state->Count++] = header;
        return (T*)slot;
    }

    public bool AddMidi(int time, int port, byte status, byte data1, byte data2)
    {
        var e = Next<ClapEventMidi>(ClapEventType.Midi, time);
        if (e == null) return false;
        e->PortIndex = (ushort)port;
        e->Data[0] = status;
        e->Data[1] = data1;
        e->Data[2] = data2;
        return true;
    }

    public bool AddSysEx(int time, int port, ReadOnlySpan<byte> data)
    {
        if (data.Length == 0 || _sysExUsed + data.Length > SysExBytes) return false;
        var e = Next<ClapEventMidiSysEx>(ClapEventType.MidiSysEx, time);
        if (e == null) return false;
        var copy = _sysEx + _sysExUsed;
        data.CopyTo(new Span<byte>(copy, data.Length));
        _sysExUsed += data.Length;
        e->PortIndex = (ushort)port;
        e->Buffer = copy;
        e->Size = (uint)data.Length;
        return true;
    }

    public bool AddNote(int time, ClapEventType type, int port, int channel, int key, double velocity)
    {
        var e = Next<ClapEventNote>(type, time);
        if (e == null) return false;
        e->NoteId = -1;
        e->PortIndex = (short)port;
        e->Channel = (short)channel;
        e->Key = (short)key;
        e->Velocity = velocity;
        return true;
    }

    public bool AddParam(int time, uint id, void* cookie, double value)
    {
        var e = Next<ClapEventParamValue>(ClapEventType.ParamValue, time);
        if (e == null) return false;
        e->ParamId = id;
        e->Cookie = cookie;
        e->NoteId = -1;
        e->PortIndex = -1;
        e->Channel = -1;
        e->Key = -1;
        e->Value = value;
        return true;
    }

    /// <summary>
    /// 時刻の順に並べる (同じ時刻は、積んだ順を保つ)。CLAP は、一覧が時刻の順であることを求める。
    /// ふつうは、ほとんど並んだまま積むので、挿入ソートで足りる (メモリを確保しない)。
    /// </summary>
    public void SortByTime()
    {
        var items = _state->Items;
        var count = _state->Count;
        for (int i = 1; i < count; i++)
        {
            var item = items[i];
            var time = item->Time;
            int j = i - 1;
            while (j >= 0 && items[j]->Time > time)
            {
                items[j + 1] = items[j];
                j--;
            }
            items[j + 1] = item;
        }
    }

    /// <summary>テスト用: 積んだイベントの見出し。</summary>
    internal ClapEventHeader* this[int index] => (uint)index < (uint)_state->Count ? _state->Items[index] : null;

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    static uint Size(ClapInputEvents* list) => list == null || list->Ctx == null ? 0 : (uint)((State*)list->Ctx)->Count;

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    static ClapEventHeader* Get(ClapInputEvents* list, uint index)
    {
        if (list == null || list->Ctx == null) return null;
        var state = (State*)list->Ctx;
        return index < (uint)state->Count ? state->Items[index] : null;
    }

    public void Dispose()
    {
        NativeMemory.Free(List);
        NativeMemory.Free(_sysEx);
        NativeMemory.Free(_slots);
        NativeMemory.Free(_state->Items);
        NativeMemory.Free(_state);
    }
}

/// <summary>
/// プラグインが出すイベントの受け口 (clap_output_events)。try_push で受け取ったイベントを、ネイティブの領域にそのまま写す。
/// SysEx の本体は写さない (受け取らない)。
/// </summary>
internal sealed unsafe class ClapOutputEventList : IDisposable
{
    public const int MaxEvents = 1024;
    const int Slot = 64;

    [StructLayout(LayoutKind.Sequential)]
    struct State
    {
        public int Count;
        public byte* Slots;
    }

    readonly State* _state;

    public ClapOutputEventList()
    {
        _state = (State*)NativeMemory.AllocZeroed((nuint)sizeof(State));
        _state->Slots = (byte*)NativeMemory.AllocZeroed(MaxEvents * Slot);
        List = (ClapOutputEvents*)NativeMemory.AllocZeroed((nuint)sizeof(ClapOutputEvents));
        List->Ctx = _state;
        List->TryPush = &TryPush;
    }

    public ClapOutputEvents* List { get; }

    public int Count => _state->Count;

    public ClapEventHeader* this[int index] => (uint)index < (uint)_state->Count ? (ClapEventHeader*)(_state->Slots + index * Slot) : null;

    public void Clear() => _state->Count = 0;

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    static byte TryPush(ClapOutputEvents* list, ClapEventHeader* e)
    {
        if (list == null || list->Ctx == null || e == null) return 0;
        var state = (State*)list->Ctx;
        // 知らない空間のイベントと、領域に入らない大きさのものは、受け取らない (受け取ったことにして捨てる)
        if (e->SpaceId != ClapConstants.CoreEventSpaceId || e->Size < sizeof(ClapEventHeader) || e->Size > Slot) return 1;
        if (state->Count >= MaxEvents) return 0;
        Buffer.MemoryCopy(e, state->Slots + state->Count * Slot, Slot, e->Size);
        state->Count++;
        return 1;
    }

    public void Dispose()
    {
        NativeMemory.Free(List);
        NativeMemory.Free(_state->Slots);
        NativeMemory.Free(_state);
    }
}
