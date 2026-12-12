// SPDX-License-Identifier: MIT AND BSD-3-Clause
// Copyright (C) 2026 nanitaro

// VST 2.x の ABI 定義。
// 名前と値は vst2sdk (https://github.com/Xaymar/vst2sdk, external/vst2sdk/include/vst.h) に従う。
//
// vst2sdk: Copyright 2020 Michael Fabian 'Xaymar' Dirks. BSD-3-Clause.
// 全文は external/vst2sdk/LICENSE を参照。
// Tumiki が書いた部分は MIT、vst2sdk から写した名前と値は BSD-3-Clause なので、両方の条件を残す表記にしている。
//
// vst.h と意図的に変えている点:
//   - ホストのコールバックの p_int2 は int64_t ではなくポインタ幅 (nint)。int64_t だと x86 で後ろの引数の位置がずれる。
//   - vst_events_t は「count(int32), reserved(ポインタ幅), ポインタ配列を構造体内に直接持つ」。
//     vst.h の「reserved(int32), ポインタ配列へのポインタ」では、x64 の SOUND Canvas VA がアクセス違反で落ちた (フェーズ0で確認)。
//   - ホストのオペコード 0x06 と 0x07 は vst.h では未命名のため、こちらで名前を付けている。

using System.Runtime.InteropServices;

namespace Tumiki.Vst2.Interop;

public static class VstConstants
{
    /// <summary>'VstP'</summary>
    public const int MagicNumber = 0x56737450;
    public const int HostVstVersion = 2400;
}

public enum VstHostOpcode
{
    Automate = 0x00,
    VstVersion = 0x01,
    CurrentEffectId = 0x02,
    KeepAliveOrIdle = 0x03,
    // 0x06: VST 2.0 の「MIDI を受け取りたい」通知 (vst2sdk では未命名)
    WantMidi = 0x06,
    // 0x07: 時間情報の取得 (vst2sdk では未命名、構造体も未定義)
    GetTime = 0x07,
    Event = 0x09,
    IoModified = 0x0D,
    EditorResize = 0x0F,
    GetSampleRate = 0x10,
    GetBlockSize = 0x11,
    InputLatency = 0x12,
    OutputLatency = 0x13,
    GetActiveThread = 0x17,
    VendorName = 0x20,
    ProductName = 0x21,
    VendorVersion = 0x22,
    Custom = 0x23,
    Supports = 0x25,
    Language = 0x26,
    GetEffectDirectory = 0x29,
    EditorUpdate = 0x2A,
    ParamStartEdit = 0x2B,
    ParamStopEdit = 0x2C,
}

public enum VstEffectOpcode
{
    Create = 0x00,
    Destroy = 0x01,
    SetProgram = 0x02,
    GetProgram = 0x03,
    SetProgramName = 0x04,
    GetProgramName = 0x05,
    ParamGetLabel = 0x06,
    ParamGetValue = 0x07,
    ParamGetName = 0x08,
    SetSampleRate = 0x0A,
    GetProgramNameIndexed = 0x1D,
    SetBlockSize = 0x0B,
    SuspendResume = 0x0C,
    EditorGetRect = 0x0D,
    EditorOpen = 0x0E,
    EditorClose = 0x0F,
    EditorKeepAlive = 0x13,
    GetChunkData = 0x17,
    SetChunkData = 0x18,
    Event = 0x19,
    ParamIsAutomatable = 0x1A,
    InputGetProperties = 0x21,
    OutputGetProperties = 0x22,
    Category = 0x23,
    SetSpeakerArrangement = 0x2A,
    Bypass = 0x2C,
    EffectName = 0x2D,
    VendorName = 0x2F,
    ProductName = 0x30,
    VendorVersion = 0x31,
    Supports = 0x33,
    TailSamples = 0x34,
    Idle = 0x35,
    VstVersion = 0x3A,
    ProgramSetBegin = 0x43,
    ProgramSetEnd = 0x44,
    ContainerNextEffectId = 0x46,
    ProcessBegin = 0x47,
    ProcessEnd = 0x48,
}

public enum VstEffectCategory
{
    Uncategorized = 0x00,
    Effect = 0x01,
    Instrument = 0x02,
    Metering = 0x03,
    Mastering = 0x04,
    Spatial = 0x05,
    DelayOrEcho = 0x06,
    External = 0x07,
    Restoration = 0x08,
    Offline = 0x09,
    Container = 0x0A,
    WaveGenerator = 0x0B,
}

[Flags]
public enum VstEffectFlags
{
    None = 0,
    Editor = 1 << 0,
    SupportsFloat = 1 << 4,
    Chunks = 1 << 5,
    Instrument = 1 << 8,
    SilentTail = 1 << 9,
    SupportsDouble = 1 << 12,
}

public enum VstEventType
{
    Midi = 1,
    MidiSysEx = 6,
}

/// <summary>vst_effect_t</summary>
[StructLayout(LayoutKind.Sequential)]
public unsafe struct VstEffect
{
    public int MagicNumber;
    public delegate* unmanaged[Cdecl]<VstEffect*, int, int, nint, void*, float, nint> Control;
    public delegate* unmanaged[Cdecl]<VstEffect*, float**, float**, int, void> Process;
    public delegate* unmanaged[Cdecl]<VstEffect*, uint, float, void> SetParameter;
    public delegate* unmanaged[Cdecl]<VstEffect*, uint, float> GetParameter;
    public int NumPrograms;
    public int NumParams;
    public int NumInputs;
    public int NumOutputs;
    public VstEffectFlags Flags;
    public void* Unknown00;
    public void* Unknown01;
    public int Delay;
    public int Unknown02;
    public int Unknown03;
    public float InputOutputRatio;
    public void* EffectInternal;
    public void* HostInternal;
    public int UniqueId;
    public int Version;
    public delegate* unmanaged[Cdecl]<VstEffect*, float**, float**, int, void> ProcessFloat;
    public delegate* unmanaged[Cdecl]<VstEffect*, double**, double**, int, void> ProcessDouble;
}

/// <summary>vst_event_t (32 バイト)。</summary>
[StructLayout(LayoutKind.Sequential, Size = 32)]
public struct VstEvent
{
    public VstEventType Type;
    /// <summary>type と size を除いたバイト数 (24)。</summary>
    public int Size;
    /// <summary>ブロック先頭からのサンプルオフセット。</summary>
    public int Offset;
}

/// <summary>vst_event_midi_t</summary>
[StructLayout(LayoutKind.Sequential, Size = 32)]
public unsafe struct VstMidiEvent
{
    public VstEventType Type;
    public int Size;
    public int Offset;
    public int IsRealTime;
    public int Length;
    public int NoteOffset;
    public fixed byte Data[4];
    public sbyte Tune;
    public sbyte Velocity;
    private fixed byte _pad01[2];
}

/// <summary>vst_event_midi_sysex_t</summary>
[StructLayout(LayoutKind.Sequential)]
public unsafe struct VstMidiSysExEvent
{
    public VstEventType Type;
    public int Size;
    public int Offset;
    public int Flags;
    public int DataSize;
    public nint Pad01;
    public byte* Data;
    public nint Pad02;
}

/// <summary>vst_events_t。Events は Count 個分の可変長配列で、確保は SizeFor で行う。</summary>
[StructLayout(LayoutKind.Sequential)]
public unsafe struct VstEvents
{
    public int Count;
    public nint Reserved;
    VstEvent* _events0;

    public VstEvent** Events
    {
        get { fixed (VstEvent** p = &_events0) return p; }
    }

    public static int SizeFor(int capacity) => sizeof(nint) * 2 + sizeof(nint) * Math.Max(capacity, 1);
}

/// <summary>
/// ホストの時間情報 (audioMasterGetTime の戻り値)。vst2sdk には定義がないため、広く使われている配置 (88 バイト) で定義し、
/// 実機のプラグインで確かめている。
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 8)]
public struct VstTimeInfo
{
    public double SamplePosition;
    public double SampleRate;
    public double NanoSeconds;
    public double PpqPosition;
    public double Tempo;
    public double BarStartPosition;
    public double CycleStartPosition;
    public double CycleEndPosition;
    public int TimeSignatureNumerator;
    public int TimeSignatureDenominator;
    public int SmpteOffset;
    public int SmpteFrameRate;
    public int SamplesToNextClock;
    public VstTimeInfoFlags Flags;
}

[Flags]
public enum VstTimeInfoFlags
{
    None = 0,
    TransportChanged = 1 << 0,
    TransportPlaying = 1 << 1,
    TransportCycleActive = 1 << 2,
    TransportRecording = 1 << 3,
    NanosecondsValid = 1 << 8,
    PpqPositionValid = 1 << 9,
    TempoValid = 1 << 10,
    BarsValid = 1 << 11,
    CyclePositionValid = 1 << 12,
    TimeSignatureValid = 1 << 13,
    SmpteValid = 1 << 14,
    ClockValid = 1 << 15,
}

/// <summary>vst_rect_t</summary>
[StructLayout(LayoutKind.Sequential)]
public struct VstRect
{
    public short Top;
    public short Left;
    public short Bottom;
    public short Right;
}
