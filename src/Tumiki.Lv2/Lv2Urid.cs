// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;

namespace Tumiki.Lv2;

/// <summary>
/// URI と番号 (URID) の対応。プロセスで 1 つを、すべてのプラグインで共用する (同じ DLL のプラグインが、番号を静的な変数に覚えることがあるため)。
/// 番号は起動するたびに変わるので、ファイルには書かない。どのスレッドから呼んでもよい。
/// </summary>
internal static unsafe class Lv2Urid
{
    static readonly object s_lock = new();
    static readonly Dictionary<string, uint> s_ids = new(StringComparer.Ordinal);
    static readonly ConcurrentDictionary<uint, (string Uri, nint Native)> s_uris = new();

    public static uint Map(string uri)
    {
        lock (s_lock)
        {
            if (s_ids.TryGetValue(uri, out var id)) return id;
            id = (uint)s_ids.Count + 1;
            // プラグインは、受け取った文字列をいつまでも使ってよいので、解放しない
            s_uris[id] = (uri, (nint)NativeText.Allocate(uri));
            s_ids[uri] = id;
            return id;
        }
    }

    /// <summary>番号から URI に戻す。知らない番号は null。</summary>
    public static string? Unmap(uint id) => s_uris.TryGetValue(id, out var entry) ? entry.Uri : null;

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    public static uint MapCallback(void* handle, byte* uri)
    {
        try { return uri == null ? 0 : Map(NativeText.Read(uri)); } catch { return 0; }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    public static byte* UnmapCallback(void* handle, uint id)
    {
        try { return s_uris.TryGetValue(id, out var entry) ? (byte*)entry.Native : null; } catch { return null; }
    }
}

/// <summary>ホストが使う番号。オーディオスレッドで文字列を扱わないよう、先に求めておく。</summary>
internal static class Urids
{
    public static readonly uint Int = Lv2Urid.Map(Lv2Uris.AtomInt);
    public static readonly uint Long = Lv2Urid.Map(Lv2Uris.AtomLong);
    public static readonly uint Float = Lv2Urid.Map(Lv2Uris.AtomFloat);
    public static readonly uint Double = Lv2Urid.Map(Lv2Uris.AtomDouble);
    public static readonly uint Bool = Lv2Urid.Map(Lv2Uris.AtomBool);
    public static readonly uint String = Lv2Urid.Map(Lv2Uris.AtomString);
    public static readonly uint Path = Lv2Urid.Map(Lv2Uris.AtomPath);
    public static readonly uint Uri = Lv2Urid.Map(Lv2Uris.AtomUri);
    public static readonly uint Urid = Lv2Urid.Map(Lv2Uris.AtomUrid);
    public static readonly uint Chunk = Lv2Urid.Map(Lv2Uris.AtomChunk);
    public static readonly uint Literal = Lv2Urid.Map(Lv2Uris.AtomLiteral);
    public static readonly uint Object = Lv2Urid.Map(Lv2Uris.AtomObject);
    public static readonly uint Blank = Lv2Urid.Map(Lv2Uris.AtomBlank);
    public static readonly uint Resource = Lv2Urid.Map(Lv2Uris.AtomResource);
    public static readonly uint Property = Lv2Urid.Map(Lv2Uris.AtomProperty);
    public static readonly uint Tuple = Lv2Urid.Map(Lv2Uris.AtomTuple);
    public static readonly uint Vector = Lv2Urid.Map(Lv2Uris.AtomVector);
    public static readonly uint Sequence = Lv2Urid.Map(Lv2Uris.AtomSequence);
    public static readonly uint EventTransfer = Lv2Urid.Map(Lv2Uris.AtomEventTransfer);
    public static readonly uint AtomTransfer = Lv2Urid.Map(Lv2Uris.AtomAtomTransfer);
    public static readonly uint MidiEvent = Lv2Urid.Map(Lv2Uris.MidiEvent);
    public static readonly uint TimePosition = Lv2Urid.Map(Lv2Uris.TimePosition);
    public static readonly uint TimeFrame = Lv2Urid.Map(Lv2Uris.TimeFrame);
    public static readonly uint TimeSpeed = Lv2Urid.Map(Lv2Uris.TimeSpeed);
    public static readonly uint TimeBar = Lv2Urid.Map(Lv2Uris.TimeBar);
    public static readonly uint TimeBarBeat = Lv2Urid.Map(Lv2Uris.TimeBarBeat);
    public static readonly uint TimeBeat = Lv2Urid.Map(Lv2Uris.TimeBeat);
    public static readonly uint TimeBeatUnit = Lv2Urid.Map(Lv2Uris.TimeBeatUnit);
    public static readonly uint TimeBeatsPerBar = Lv2Urid.Map(Lv2Uris.TimeBeatsPerBar);
    public static readonly uint TimeBeatsPerMinute = Lv2Urid.Map(Lv2Uris.TimeBeatsPerMinute);
    public static readonly uint PatchGet = Lv2Urid.Map(Lv2Uris.PatchGet);
    public static readonly uint PatchSet = Lv2Urid.Map(Lv2Uris.PatchSet);
    public static readonly uint PatchPut = Lv2Urid.Map(Lv2Uris.PatchPut);
    public static readonly uint PatchProperty = Lv2Urid.Map(Lv2Uris.PatchProperty);
    public static readonly uint PatchValue = Lv2Urid.Map(Lv2Uris.PatchValue);
    public static readonly uint PatchBody = Lv2Urid.Map(Lv2Uris.PatchBody);
    public static readonly uint UiFloatProtocol = Lv2Urid.Map(Lv2Uris.UiFloatProtocol);
    public static readonly uint LogError = Lv2Urid.Map(Lv2Uris.LogError);
    public static readonly uint LogWarning = Lv2Urid.Map(Lv2Uris.LogWarning);
}

/// <summary>0 で終わる UTF-8 の文字列の受け渡し。</summary>
internal static unsafe class NativeText
{
    public static string Read(byte* p) => p == null ? "" : Marshal.PtrToStringUTF8((nint)p) ?? "";

    /// <summary>ネイティブのメモリに文字列を作る。NativeMemory.Free で解放する。</summary>
    public static byte* Allocate(string value)
    {
        var count = Encoding.UTF8.GetByteCount(value);
        var p = (byte*)NativeMemory.Alloc((nuint)count + 1);
        Encoding.UTF8.GetBytes(value, new Span<byte>(p, count));
        p[count] = 0;
        return p;
    }
}

/// <summary>プラグインに渡す構造体や文字列を置く、ネイティブのメモリ。まとめて解放する。</summary>
internal sealed unsafe class NativeArena : IDisposable
{
    readonly List<nint> _blocks = [];

    public void* Allocate(int bytes)
    {
        var p = NativeMemory.AlignedAlloc((nuint)Math.Max(8, bytes), 16);
        NativeMemory.Clear(p, (nuint)Math.Max(8, bytes));
        _blocks.Add((nint)p);
        return p;
    }

    public T* New<T>(in T value = default) where T : unmanaged
    {
        var p = (T*)Allocate(sizeof(T));
        *p = value;
        return p;
    }

    public byte* Text(string value)
    {
        var bytes = Encoding.UTF8.GetBytes(value);
        var p = (byte*)Allocate(bytes.Length + 1);
        bytes.CopyTo(new Span<byte>(p, bytes.Length));
        return p;
    }

    /// <summary>機能の一覧 (NULL で終わるポインターの配列) を作る。</summary>
    public Interop.Lv2Feature** Features(params ReadOnlySpan<(string Uri, nint Data)> features)
    {
        var list = (Interop.Lv2Feature**)Allocate((features.Length + 1) * sizeof(nint));
        for (int i = 0; i < features.Length; i++)
            list[i] = New(new Interop.Lv2Feature { Uri = Text(features[i].Uri), Data = (void*)features[i].Data });
        return list;
    }

    public void Dispose()
    {
        foreach (var block in _blocks) NativeMemory.AlignedFree((void*)block);
        _blocks.Clear();
    }
}
