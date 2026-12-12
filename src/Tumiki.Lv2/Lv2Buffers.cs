// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Tumiki.Lv2.Interop;

namespace Tumiki.Lv2;

/// <summary>
/// 1 人が書き、1 人が読む、メッセージ (番号 + バイト列) のリング。作るときだけメモリを確保する。
/// 収まらないメッセージは捨てる (書いた側に false を返す)。
/// </summary>
internal sealed unsafe class MessageRing : IDisposable
{
    const int HeaderSize = 8;

    readonly byte* _data;
    readonly int _capacity;
    long _write;
    long _read;

    /// <param name="capacity">大きさ (2 のべき乗に切り上げる)。</param>
    public MessageRing(int capacity)
    {
        _capacity = (int)System.Numerics.BitOperations.RoundUpToPowerOf2((uint)Math.Max(1024, capacity));
        _data = (byte*)NativeMemory.AlignedAlloc((nuint)_capacity, 16);
    }

    public bool IsEmpty => Volatile.Read(ref _read) == Volatile.Read(ref _write);

    /// <summary>読む側の置き場に要る大きさ (これより長いメッセージは書けない)。</summary>
    public int MaxMessage => _capacity / 2;

    public bool TryWrite(uint tag, void* data, uint size)
    {
        if (size > MaxMessage || data == null && size > 0) return false;
        var write = _write;
        if (_capacity - (write - Volatile.Read(ref _read)) < HeaderSize + size) return false;
        var header = stackalloc uint[2] { tag, size };
        CopyIn(write, (byte*)header, HeaderSize);
        CopyIn(write + HeaderSize, (byte*)data, (int)size);
        Volatile.Write(ref _write, write + HeaderSize + size);
        return true;
    }

    /// <summary>次のメッセージを destination (MaxMessage 以上) に取り出す。</summary>
    public bool TryRead(byte* destination, out uint tag, out uint size)
    {
        tag = size = 0;
        var read = _read;
        if (read == Volatile.Read(ref _write)) return false;
        var header = stackalloc uint[2];
        CopyOut(read, (byte*)header, HeaderSize);
        tag = header[0];
        size = header[1];
        CopyOut(read + HeaderSize, destination, (int)size);
        Volatile.Write(ref _read, read + HeaderSize + size);
        return true;
    }

    /// <summary>読む側から、溜まっているものを捨てる。</summary>
    public void Clear() => Volatile.Write(ref _read, Volatile.Read(ref _write));

    void CopyIn(long position, byte* source, int size)
    {
        var start = (int)(position & (_capacity - 1));
        var first = Math.Min(size, _capacity - start);
        Unsafe.CopyBlockUnaligned(_data + start, source, (uint)first);
        if (size > first) Unsafe.CopyBlockUnaligned(_data, source + first, (uint)(size - first));
    }

    void CopyOut(long position, byte* destination, int size)
    {
        var start = (int)(position & (_capacity - 1));
        var first = Math.Min(size, _capacity - start);
        Unsafe.CopyBlockUnaligned(destination, _data + start, (uint)first);
        if (size > first) Unsafe.CopyBlockUnaligned(destination + first, _data, (uint)(size - first));
    }

    public void Dispose() => NativeMemory.AlignedFree(_data);
}

/// <summary>
/// atom の Sequence のバッファ 1 つ (プラグインの atom のポートにつなぐ)。
/// 入力は、<see cref="Begin"/> → <see cref="Add"/> → <see cref="Build"/> の順。プラグインは時刻の順を求めるので、Build で並べ直す。
/// 出力は、<see cref="PrepareOutput"/> のあと、プラグインが書いたものを <see cref="First"/> / <see cref="Next"/> でたどる。
/// </summary>
internal sealed unsafe class SequenceBuffer : IDisposable
{
    const int MaxEvents = 4096;

    readonly byte* _staging;
    readonly (int Frame, int Position)[] _events;
    int _count;
    int _used;

    /// <summary>バッファの大きさ (先頭の Lv2Atom を含む)。</summary>
    public int Capacity { get; }

    public Lv2AtomSequence* Sequence { get; }

    public SequenceBuffer(int capacity, bool isInput)
    {
        Capacity = (Math.Max(1024, capacity) + 7) & ~7;
        Sequence = (Lv2AtomSequence*)NativeMemory.AlignedAlloc((nuint)Capacity, 16);
        NativeMemory.Clear(Sequence, (nuint)Capacity);
        _staging = isInput ? (byte*)NativeMemory.AlignedAlloc((nuint)Capacity, 16) : null;
        _events = isInput ? new (int, int)[MaxEvents] : [];
        WriteEmpty();
    }

    static int Pad(int size) => (size + 7) & ~7;

    public void Begin()
    {
        _count = 0;
        _used = 0;
    }

    /// <summary>イベントを足す。収まらなければ false。</summary>
    public bool Add(int frame, uint type, void* body, int size)
    {
        var total = sizeof(Lv2AtomEvent) + Pad(size);
        if (size < 0 || _count >= _events.Length || total > Capacity - sizeof(Lv2AtomSequence) - _used) return false;
        var e = (Lv2AtomEvent*)(_staging + _used);
        e->Frames = frame;
        e->Body.Size = (uint)size;
        e->Body.Type = type;
        if (size > 0)
        {
            // 詰め物も 0 にしておく
            *(long*)((byte*)(e + 1) + Pad(size) - 8) = 0;
            Unsafe.CopyBlockUnaligned(e + 1, body, (uint)size);
        }
        _events[_count++] = (frame, _used);
        _used += total;
        return true;
    }

    /// <summary>足したイベントを、時刻の順 (同じ時刻は足した順) に並べて、Sequence を作る。</summary>
    /// <param name="isSequence">false なら、Sequence を受けないポートなので、空の atom にする。</param>
    public void Build(bool isSequence = true)
    {
        for (int i = 1; i < _count; i++)
        {
            var item = _events[i];
            var j = i - 1;
            for (; j >= 0 && _events[j].Frame > item.Frame; j--) _events[j + 1] = _events[j];
            _events[j + 1] = item;
        }
        WriteEmpty();
        if (!isSequence)
        {
            Sequence->Atom = default;
            return;
        }
        var destination = (byte*)(Sequence + 1);
        for (int i = 0; i < _count; i++)
        {
            var source = (Lv2AtomEvent*)(_staging + _events[i].Position);
            var size = (uint)(sizeof(Lv2AtomEvent) + Pad((int)source->Body.Size));
            Unsafe.CopyBlockUnaligned(destination, source, size);
            destination += size;
        }
        Sequence->Atom.Size += (uint)_used;
    }

    void WriteEmpty()
    {
        Sequence->Atom.Type = Urids.Sequence;
        Sequence->Atom.Size = 8;
        Sequence->Unit = 0;
        Sequence->Pad = 0;
    }

    /// <summary>プラグインが書く前の形にする: 型は Chunk、大きさは書ける量 (atom の決まり)。</summary>
    public void PrepareOutput()
    {
        Sequence->Atom.Type = Urids.Chunk;
        Sequence->Atom.Size = (uint)(Capacity - sizeof(Lv2Atom));
        Sequence->Unit = 0;
        Sequence->Pad = 0;
    }

    public Lv2AtomEvent* First() => Check((byte*)(Sequence + 1));

    public Lv2AtomEvent* Next(Lv2AtomEvent* e) => Check((byte*)(e + 1) + Pad((int)e->Body.Size));

    /// <summary>プラグインが書いた大きさを信用せず、バッファの中に収まるイベントだけを返す。</summary>
    Lv2AtomEvent* Check(byte* p)
    {
        if (Sequence->Atom.Type != Urids.Sequence) return null;
        var start = (byte*)Sequence;
        var length = Math.Min((long)Sequence->Atom.Size + sizeof(Lv2Atom), Capacity);
        if (p - start + sizeof(Lv2AtomEvent) > length) return null;
        var e = (Lv2AtomEvent*)p;
        return e->Body.Size <= length - (p - start) - sizeof(Lv2AtomEvent) ? e : null;
    }

    public void Dispose()
    {
        NativeMemory.AlignedFree(Sequence);
        if (_staging != null) NativeMemory.AlignedFree(_staging);
    }
}

/// <summary>固定の長さの置き場に、atom の Object を書く (メモリを確保しない)。</summary>
internal unsafe ref struct ObjectWriter
{
    readonly Span<byte> _buffer;

    public ObjectWriter(Span<byte> buffer, uint otype)
    {
        _buffer = buffer;
        MemoryMarshal.Write(buffer, new Lv2AtomObjectBody { Id = 0, Otype = otype });
        Length = sizeof(Lv2AtomObjectBody);
    }

    /// <summary>書いた長さ (Object の本体の大きさ)。</summary>
    public int Length { get; private set; }

    public void Add<T>(uint key, uint type, T value) where T : unmanaged
    {
        var total = sizeof(Lv2AtomPropertyBody) + ((sizeof(T) + 7) & ~7);
        var target = _buffer.Slice(Length, total);
        target.Clear();
        MemoryMarshal.Write(target, new Lv2AtomPropertyBody { Key = key, Value = new Lv2Atom { Size = (uint)sizeof(T), Type = type } });
        MemoryMarshal.Write(target[sizeof(Lv2AtomPropertyBody)..], value);
        Length += total;
    }
}
