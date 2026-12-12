// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Runtime.InteropServices;

namespace Tumiki.Dx.Interop;

// DirectX プラグイン (DX / DXi) を扱うのに要る、COM と DirectShow と MFX の定義 (使う分だけ)。
// DX / DXi は DirectShow のフィルター (IBaseFilter) で、DXi はさらに MFX の IMfxSoftSynth を持つ。
// DirectShow などの定義は Windows SDK (strmif.h、ocidl.h、mediaobj.h、medparam.h) の宣言から、MFX の定義は
// Cakewalk DXi 2 SDK 2.0.2.2 の MFX の定義 (MidiFilter.h、MfxTime.h) から、C# で書き起こした。SDK のコードそのものは取り込んでいない。
// 構造体の大きさと位置は DxAbiTests が見張る。

/// <summary>HRESULT の値。</summary>
internal static class HResult
{
    public const int S_OK = 0;
    public const int S_FALSE = 1;
    public const int E_NOTIMPL = unchecked((int)0x80004001);
    public const int E_NOINTERFACE = unchecked((int)0x80004002);
    public const int E_POINTER = unchecked((int)0x80004003);
    public const int E_FAIL = unchecked((int)0x80004005);
    public const int E_UNEXPECTED = unchecked((int)0x8000FFFF);
    public const int E_OUTOFMEMORY = unchecked((int)0x8007000E);
    public const int E_INVALIDARG = unchecked((int)0x80070057);
    public const int CLASS_E_CLASSNOTAVAILABLE = unchecked((int)0x80040111);
    public const int VFW_E_ALREADY_CONNECTED = unchecked((int)0x80040204);
    public const int VFW_E_NOT_CONNECTED = unchecked((int)0x80040209);
    public const int VFW_E_TYPE_NOT_ACCEPTED = unchecked((int)0x8004022A);
    public const int VFW_E_NOT_COMMITTED = unchecked((int)0x80040211);
    public const int VFW_E_BADALIGN = unchecked((int)0x8004020E);
    public const int VFW_E_NO_ALLOCATOR = unchecked((int)0x8004020A);
    public const int VFW_E_SIZENOTSET = unchecked((int)0x80040212);

    public static bool Failed(int hr) => hr < 0;
}

/// <summary>インターフェイスとクラスの GUID。</summary>
internal static class DxGuids
{
    public static readonly Guid IID_IUnknown = new("00000000-0000-0000-C000-000000000046");
    public static readonly Guid IID_IClassFactory = new("00000001-0000-0000-C000-000000000046");
    public static readonly Guid IID_IPersist = new("0000010c-0000-0000-C000-000000000046");
    public static readonly Guid IID_IPersistStream = new("00000109-0000-0000-C000-000000000046");

    // DirectShow (strmif.h)
    public static readonly Guid IID_IMediaFilter = new("56a86899-0ad4-11ce-b03a-0020af0ba770");
    public static readonly Guid IID_IBaseFilter = new("56a86895-0ad4-11ce-b03a-0020af0ba770");
    public static readonly Guid IID_IFilterGraph = new("56a8689f-0ad4-11ce-b03a-0020af0ba770");
    public static readonly Guid IID_IPin = new("56a86891-0ad4-11ce-b03a-0020af0ba770");
    public static readonly Guid IID_IEnumPins = new("56a86892-0ad4-11ce-b03a-0020af0ba770");
    public static readonly Guid IID_IEnumMediaTypes = new("89c31040-846b-11ce-97d3-00aa0055595a");
    public static readonly Guid IID_IMemInputPin = new("56a8689d-0ad4-11ce-b03a-0020af0ba770");
    public static readonly Guid IID_IMemAllocator = new("56a8689c-0ad4-11ce-b03a-0020af0ba770");
    public static readonly Guid IID_IMediaSample = new("56a8689a-0ad4-11ce-b03a-0020af0ba770");

    public static readonly Guid MEDIATYPE_Audio = new("73647561-0000-0010-8000-00AA00389B71");
    public static readonly Guid MEDIASUBTYPE_PCM = new("00000001-0000-0010-8000-00AA00389B71");
    public static readonly Guid MEDIASUBTYPE_IEEE_FLOAT = new("00000003-0000-0010-8000-00AA00389B71");
    public static readonly Guid FORMAT_WaveFormatEx = new("05589f81-c356-11ce-bf01-00aa0055595a");

    // プロパティページ (ocidl.h)
    public static readonly Guid IID_ISpecifyPropertyPages = new("B196B28B-BAB4-101A-B69C-00AA00341D07");
    public static readonly Guid IID_IPropertyPage = new("B196B28D-BAB4-101A-B69C-00AA00341D07");
    public static readonly Guid IID_IPropertyPageSite = new("B196B28C-BAB4-101A-B69C-00AA00341D07");

    // DMO (mediaobj.h、medparam.h)
    public static readonly Guid IID_IMediaObject = new("d8ad0f58-5494-4102-97c5-ec798e59bcf4");
    public static readonly Guid IID_IMediaParamInfo = new("6d6cbb60-a223-44aa-842f-a2f06750be6d");
    public static readonly Guid IID_IMediaParams = new("6d6cbb61-a223-44aa-842f-a2f06750be6e");

    // MFX (DXi 2 SDK の MidiFilter.h)
    public static readonly Guid IID_IMfxSoftSynth = new("5bbdf239-3046-4daa-8add-3b9373545b74");
    public static readonly Guid IID_IMfxSoftSynth2 = new("6e88453f-4a85-4159-b658-88c43d288287");
    public static readonly Guid IID_IMfxTempoMap = new("ff76f7c3-f166-11d1-a8e0-0000a0090daf");
    public static readonly Guid IID_IMfxMeterMap = new("ff76f7c4-f166-11d1-a8e0-0000a0090daf");
    public static readonly Guid IID_IMfxTimeConverter = new("ff94aba0-4df9-4120-947d-5e303e49b81f");
    public static readonly Guid IID_IMfxDataQueue = new("7a37a621-1b1b-11d2-a8e0-0000a0090daf");
    public static readonly Guid IID_IMfxNotify = new("753b2366-6cd2-4e61-999b-9128fcdb7bcd");
    public static readonly Guid IID_IMfxEventQueue = new("ff76f7c2-f166-11d1-a8e0-0000a0090daf");
    public static readonly Guid IID_IMfxEventQueue2 = new("c51273a1-f0ea-11d2-a8e0-0000a0090daf");
    public static readonly Guid IID_IMfxBufferFactory = new("c779b641-ede2-11d2-a8e0-0000a0090daf");
}

/// <summary>AM_MEDIA_TYPE (strmif.h)。</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct AmMediaType
{
    public Guid MajorType;
    public Guid SubType;
    public int FixedSizeSamples;
    public int TemporalCompression;
    public uint SampleSize;
    public Guid FormatType;
    public nint Unk;
    public uint FormatSize;
    public nint Format;
}

/// <summary>WAVEFORMATEX (mmreg.h。2 バイト詰め)。</summary>
[StructLayout(LayoutKind.Sequential, Pack = 2)]
internal struct WaveFormatEx
{
    public ushort FormatTag;
    public ushort Channels;
    public uint SamplesPerSec;
    public uint AvgBytesPerSec;
    public ushort BlockAlign;
    public ushort BitsPerSample;
    public ushort Size;

    public const ushort WAVE_FORMAT_PCM = 1;
    public const ushort WAVE_FORMAT_IEEE_FLOAT = 3;
}

/// <summary>ALLOCATOR_PROPERTIES (strmif.h)。</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct AllocatorProperties
{
    public int Buffers;
    public int BufferSize;
    public int Align;
    public int Prefix;
}

internal enum PinDirection
{
    Input = 0,
    Output = 1,
}

internal enum FilterState
{
    Stopped = 0,
    Paused = 1,
    Running = 2,
}

/// <summary>PIN_INFO (strmif.h)。名前は 128 文字。</summary>
[StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
internal unsafe struct PinInfo
{
    public nint Filter;
    public PinDirection Direction;
    public fixed char Name[128];
}

/// <summary>FILTER_INFO (strmif.h)。</summary>
[StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
internal unsafe struct FilterInfo
{
    public fixed char Name[128];
    public nint Graph;
}

/// <summary>CAUUID (ocidl.h)。</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct CaUuid
{
    public uint Count;
    public nint Elements;
}

/// <summary>PROPPAGEINFO (ocidl.h)。</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct PropPageInfo
{
    public uint Size;
    public nint Title;
    public int Width;
    public int Height;
    public nint DocString;
    public nint HelpFile;
    public uint HelpContext;
}

[StructLayout(LayoutKind.Sequential)]
internal struct NativeRect
{
    public int Left;
    public int Top;
    public int Right;
    public int Bottom;
}

/// <summary>MP_PARAMINFO (medparam.h)。</summary>
[StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
internal unsafe struct MpParamInfo
{
    public MpType Type;
    public uint Caps;
    public float MinValue;
    public float MaxValue;
    public float NeutralValue;
    public fixed char UnitText[32];
    public fixed char Label[32];
}

internal enum MpType
{
    BeginEnum = 0,
    Int = 0,
    Float = 1,
    Bool = 2,
    Enum = 3,
}

internal enum MfxTimeFormat
{
    Null = 0,
    Seconds = 1,
    Samples = 2,
    Ticks = 3,
    UTicks = 4,
    Mbt = 5,
}

/// <summary>MFX_TIME (MfxTime.h)。共用体の中身は、使う形式 (秒・サンプル・tick) だけを読み書きする。</summary>
[StructLayout(LayoutKind.Explicit, Size = 16)]
internal struct MfxTime
{
    [FieldOffset(0)] public MfxTimeFormat Format;
    [FieldOffset(8)] public double Seconds;
    [FieldOffset(8)] public long Samples;
    [FieldOffset(8)] public int Ticks;
    [FieldOffset(8)] public long UTicks;
}

/// <summary>MfxData (MidiFilter.h。1 バイト詰め)。時刻 (tick) と、midiOutShortMsg の形の 3 バイト。</summary>
[StructLayout(LayoutKind.Sequential, Pack = 1)]
internal struct MfxData
{
    public int Time;
    public uint Data;
}

/// <summary>
/// MfxEvent (MidiFilter.h。1 バイト詰め) の配置。SysEx は、種類 <see cref="Sysx"/> で、バッファのハンドル (MFX_HBUFFER) を持つ。
/// MFX_HBUFFER は Windows では DECLARE_HANDLE のポインターなので、共用体の大きさ (ノートの 7 バイトと、ハンドル) が、x64 と x86 で違う。
/// そのため、構造体は作らず、位置と大きさを定数で持って、バイト列に直接書く。
/// </summary>
internal static class MfxEventLayout
{
    public const int Time = 0;       // LONG m_lTime (tick)
    public const int Port = 4;       // BYTE m_byPort
    public const int Channel = 5;    // BYTE m_byChan
    public const int Type = 6;       // enum Type (4 バイト)
    public const int Payload = 10;   // 共用体の始まり (ハンドルは、ここから)

    /// <summary>MfxEvent::Sysx (Note = 0, KeyAft, Control, Patch, ChanAft, Wheel, RPN, NRPN, Sysx = 8)。</summary>
    public const int Sysx = 8;

    /// <summary>1 つの MfxEvent の大きさ。x64 は 18 バイト (10 + ハンドル 8)、x86 は 17 バイト (10 + ノートの 7)。</summary>
    public static readonly int Size = Payload + Math.Max(7, nint.Size);
}

/// <summary>ole32 と kernel32 の関数。</summary>
internal static unsafe partial class Native
{
    [LibraryImport("ole32.dll")]
    public static partial nint CoTaskMemAlloc(nuint size);

    [LibraryImport("ole32.dll")]
    public static partial void CoTaskMemFree(nint p);

    [LibraryImport("ole32.dll")]
    public static partial int CreateStreamOnHGlobal(nint hGlobal, int deleteOnRelease, out nint stream);

    [LibraryImport("ole32.dll")]
    public static partial int GetHGlobalFromStream(nint stream, out nint hGlobal);

    [LibraryImport("ole32.dll")]
    public static partial int CoInitializeEx(nint reserved, uint coInit);

    [LibraryImport("ole32.dll")]
    public static partial int CoCreateInstance(Guid* clsid, nint outer, uint context, Guid* iid, out nint ppv);

    [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    public static partial nint LoadLibraryW(string path);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool FreeLibrary(nint module);

    [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf8)]
    public static partial nint GetProcAddress(nint module, string name);

    [LibraryImport("kernel32.dll")]
    public static partial nint GlobalLock(nint hMem);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool GlobalUnlock(nint hMem);

    [LibraryImport("kernel32.dll")]
    public static partial nuint GlobalSize(nint hMem);

    [LibraryImport("user32.dll")]
    public static partial nint GetWindow(nint hwnd, uint command);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool GetWindowRect(nint hwnd, out NativeRect rect);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool IsWindowVisible(nint hwnd);

    public const uint GW_HWNDNEXT = 2;
    public const uint GW_CHILD = 5;

    public const uint CLSCTX_INPROC_SERVER = 1;
}
