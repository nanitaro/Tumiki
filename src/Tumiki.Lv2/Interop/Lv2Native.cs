// SPDX-License-Identifier: MIT AND ISC
// Copyright (C) 2026 nanitaro
//
// LV2 1.18.10 のヘッダー (include/lv2/) と、KXStudio の programs 拡張 (lv2_programs.h) の定義を、C# に書き起こしたもの (使う分だけ)。
// Copyright 2006-2012 Steve Harris, David Robillard.
// Copyright 2000-2002 Richard W.E. Furse, Paul Barton-Davis, Stefan Westerfeld.
// Copyright 2012 Filipe Coelho (programs 拡張)
// ライセンスの原文は licenses/LV2.txt と licenses/LV2-Programs.txt。

using System.Runtime.InteropServices;

namespace Tumiki.Lv2.Interop;

// ---- core ----

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct Lv2Feature
{
    public byte* Uri;
    public void* Data;
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct Lv2Descriptor
{
    public byte* Uri;
    public delegate* unmanaged[Cdecl]<Lv2Descriptor*, double, byte*, Lv2Feature**, void*> Instantiate;
    public delegate* unmanaged[Cdecl]<void*, uint, void*, void> ConnectPort;
    public delegate* unmanaged[Cdecl]<void*, void> Activate;
    public delegate* unmanaged[Cdecl]<void*, uint, void> Run;
    public delegate* unmanaged[Cdecl]<void*, void> Deactivate;
    public delegate* unmanaged[Cdecl]<void*, void> Cleanup;
    public delegate* unmanaged[Cdecl]<byte*, void*> ExtensionData;
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct Lv2LibDescriptor
{
    public void* Handle;
    public uint Size;
    public delegate* unmanaged[Cdecl]<void*, void> Cleanup;
    public delegate* unmanaged[Cdecl]<void*, uint, Lv2Descriptor*> GetPlugin;
}

// ---- urid ----

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct Lv2UridMapFeature
{
    public void* Handle;
    public delegate* unmanaged[Cdecl]<void*, byte*, uint> Map;
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct Lv2UridUnmapFeature
{
    public void* Handle;
    public delegate* unmanaged[Cdecl]<void*, uint, byte*> Unmap;
}

// ---- atom (すべて、8 バイトの境界に置く) ----

[StructLayout(LayoutKind.Sequential)]
internal struct Lv2Atom
{
    public uint Size;
    public uint Type;
}

[StructLayout(LayoutKind.Sequential)]
internal struct Lv2AtomSequence
{
    public Lv2Atom Atom;
    public uint Unit;
    public uint Pad;
}

[StructLayout(LayoutKind.Sequential)]
internal struct Lv2AtomEvent
{
    public long Frames;
    public Lv2Atom Body;
}

[StructLayout(LayoutKind.Sequential)]
internal struct Lv2AtomObjectBody
{
    public uint Id;
    public uint Otype;
}

[StructLayout(LayoutKind.Sequential)]
internal struct Lv2AtomPropertyBody
{
    public uint Key;
    public uint Context;
    public Lv2Atom Value;
}

// ---- options ----

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct Lv2Option
{
    public int Context;
    public uint Subject;
    public uint Key;
    public uint Size;
    public uint Type;
    public void* Value;
}

// ---- worker ----

internal static class Lv2WorkerStatus
{
    public const int Success = 0;
    public const int ErrorUnknown = 1;
    public const int ErrorNoSpace = 2;
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct Lv2WorkerInterface
{
    public delegate* unmanaged[Cdecl]<void*, delegate* unmanaged[Cdecl]<void*, uint, void*, int>, void*, uint, void*, int> Work;
    public delegate* unmanaged[Cdecl]<void*, uint, void*, int> WorkResponse;
    public delegate* unmanaged[Cdecl]<void*, int> EndRun;
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct Lv2WorkerSchedule
{
    public void* Handle;
    public delegate* unmanaged[Cdecl]<void*, uint, void*, int> ScheduleWork;
}

// ---- state ----

internal static class Lv2StateStatus
{
    public const int Success = 0;
    public const int ErrorUnknown = 1;
    public const int ErrorBadFlags = 3;
}

[Flags]
internal enum Lv2StateFlags : uint
{
    None = 0,
    IsPod = 1,
    IsPortable = 2,
    IsNative = 4,
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct Lv2StateInterface
{
    public delegate* unmanaged[Cdecl]<void*, delegate* unmanaged[Cdecl]<void*, uint, void*, nuint, uint, uint, int>, void*, uint, Lv2Feature**, int> Save;
    public delegate* unmanaged[Cdecl]<void*, delegate* unmanaged[Cdecl]<void*, uint, nuint*, uint*, uint*, void*>, void*, uint, Lv2Feature**, int> Restore;
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct Lv2StateMapPath
{
    public void* Handle;
    public delegate* unmanaged[Cdecl]<void*, byte*, byte*> AbstractPath;
    public delegate* unmanaged[Cdecl]<void*, byte*, byte*> AbsolutePath;
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct Lv2StateFreePath
{
    public void* Handle;
    public delegate* unmanaged[Cdecl]<void*, byte*, void> FreePath;
}

// ---- log ----

/// <summary>Printf は可変長引数の関数。受け側は、スロット (ポインターの幅) の並びとして受ける (<see cref="Lv2Log"/>)。</summary>
[StructLayout(LayoutKind.Sequential)]
internal unsafe struct Lv2LogFeature
{
    public void* Handle;
    public void* Printf;
    public delegate* unmanaged[Cdecl]<void*, uint, byte*, nint*, int> VPrintf;
}

// ---- ui ----

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct Lv2UiDescriptor
{
    public byte* Uri;
    public delegate* unmanaged[Cdecl]<Lv2UiDescriptor*, byte*, byte*, delegate* unmanaged[Cdecl]<void*, uint, uint, uint, void*, void>, void*, void**, Lv2Feature**, void*> Instantiate;
    public delegate* unmanaged[Cdecl]<void*, void> Cleanup;
    public delegate* unmanaged[Cdecl]<void*, uint, uint, uint, void*, void> PortEvent;
    public delegate* unmanaged[Cdecl]<byte*, void*> ExtensionData;
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct Lv2UiResize
{
    public void* Handle;
    public delegate* unmanaged[Cdecl]<void*, int, int, int> Resize;
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct Lv2UiPortMap
{
    public void* Handle;
    public delegate* unmanaged[Cdecl]<void*, byte*, uint> PortIndex;
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct Lv2UiPortSubscribe
{
    public void* Handle;
    public delegate* unmanaged[Cdecl]<void*, uint, uint, Lv2Feature**, uint> Subscribe;
    public delegate* unmanaged[Cdecl]<void*, uint, uint, Lv2Feature**, uint> Unsubscribe;
}

/// <summary>Touch の最後の引数は C の bool (1 バイト)。</summary>
[StructLayout(LayoutKind.Sequential)]
internal unsafe struct Lv2UiTouch
{
    public void* Handle;
    public delegate* unmanaged[Cdecl]<void*, uint, byte, void> Touch;
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct Lv2UiIdleInterface
{
    public delegate* unmanaged[Cdecl]<void*, int> Idle;
}

// ---- data-access ----

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct Lv2ExtensionDataFeature
{
    public delegate* unmanaged[Cdecl]<byte*, void*> DataAccess;
}

// ---- programs (KXStudio) ----

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct Lv2ProgramDescriptor
{
    public uint Bank;
    public uint Program;
    public byte* Name;
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct Lv2ProgramsInterface
{
    public delegate* unmanaged[Cdecl]<void*, uint, Lv2ProgramDescriptor*> GetProgram;
    public delegate* unmanaged[Cdecl]<void*, uint, uint, void> SelectProgram;
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct Lv2ProgramsUiInterface
{
    public delegate* unmanaged[Cdecl]<void*, uint, uint, void> SelectProgram;
}
