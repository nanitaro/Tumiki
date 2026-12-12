// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

namespace Tumiki.Audio.Devices;

/// <summary>
/// SysEx の本体を受け渡すための、固定の大きさのバイトのリング (書き手 1 つ・読み手 1 つ)。
/// 1 件は、リングの終わりをまたがず、続けて置く (またぎそうなときは、終わりまでを飛ばして、先頭から置く)。
/// 位置は、増え続ける長い整数で持つ (リングの中の位置は、容量で割った余り)。
/// </summary>
internal sealed class SysExRing(int capacity)
{
    readonly byte[] _bytes = new byte[capacity];
    long _write;
    long _read;

    public int Capacity => _bytes.Length;

    /// <summary>書き込む (書き手のスレッド)。入らなければ -1。入ったら、読み出すときの開始位置を返す。</summary>
    public long TryWrite(ReadOnlySpan<byte> data)
    {
        if (data.Length == 0 || data.Length > _bytes.Length) return -1;
        var write = _write;
        var index = (int)(write % _bytes.Length);
        var skipped = index + data.Length > _bytes.Length ? _bytes.Length - index : 0;
        if (write + skipped + data.Length - Volatile.Read(ref _read) > _bytes.Length) return -1;
        write += skipped;
        data.CopyTo(_bytes.AsSpan((int)(write % _bytes.Length)));
        var start = write;
        Volatile.Write(ref _write, write + data.Length);
        return start;
    }

    /// <summary>start から length バイト (読み手のスレッド)。読み終わったら Release を呼ぶ。</summary>
    public ReadOnlySpan<byte> Peek(long start, int length) => _bytes.AsSpan((int)(start % _bytes.Length), length);

    /// <summary>start から length バイトを読み終えた (読み手のスレッド)。</summary>
    public void Release(long start, int length) => Volatile.Write(ref _read, start + length);
}
