// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

namespace Tumiki.Audio.Control;

/// <summary>届いた MIDI (CC / ノート) 1 つ。オーディオスレッドが書く、小さな値の組。</summary>
internal readonly record struct MidiControlEvent(byte Status, byte Data1, byte Data2);

/// <summary>
/// オーディオスレッドが書き、画面スレッドが読む、決まった大きさのリング (書き手 1 つ、読み手 1 つ。確保なし)。
/// いっぱいのときは、新しいものを捨てる (CC の連続で溢れても、画面の側が追いつけば元に戻る)。
/// </summary>
internal sealed class MidiControlRing
{
    const int Capacity = 1024;
    readonly MidiControlEvent[] _events = new MidiControlEvent[Capacity];
    int _head; // 書き手が進める
    int _tail; // 読み手が進める

    public bool TryWrite(in MidiControlEvent e)
    {
        var head = Volatile.Read(ref _head);
        var next = (head + 1) % Capacity;
        if (next == Volatile.Read(ref _tail)) return false;
        _events[head] = e;
        Volatile.Write(ref _head, next);
        return true;
    }

    public bool TryRead(out MidiControlEvent e)
    {
        var tail = Volatile.Read(ref _tail);
        if (tail == Volatile.Read(ref _head))
        {
            e = default;
            return false;
        }
        e = _events[tail];
        Volatile.Write(ref _tail, (tail + 1) % Capacity);
        return true;
    }
}
