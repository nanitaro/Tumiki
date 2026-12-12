// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

// CLAP の ABI 定義 (Tumiki が使う分だけ)。
// 名前と並びは CLAP 1.2.7 (https://github.com/free-audio/clap, include/clap/) に従う。
//
// CLAP: Copyright (c) 2021 Alexandre BIQUE. MIT License。全文は licenses/ を参照。
//
// C との対応で気をつける点:
//   - C の bool は 1 バイト。関数ポインタの引数と戻り値では byte にする (C# の bool は、マーシャリングで 4 バイトの BOOL になる)。
//   - 呼び出し規約 (CLAP_ABI) は、Windows では __cdecl。
//   - clap_id は uint32_t。無効な ID は uint.MaxValue。
//   - 構造体の大きさは、C と同じ規則 (各型の自然な境界) で並ぶ。ClapAbiTests で、大きさとずれを確かめる。

using System.Runtime.InteropServices;

namespace Tumiki.Clap.Interop;

public static class ClapConstants
{
    /// <summary>ホストが名乗る CLAP の版。</summary>
    public const uint VersionMajor = 1;
    public const uint VersionMinor = 2;
    public const uint VersionRevision = 7;

    public const uint InvalidId = uint.MaxValue;

    public const int NameSize = 256;
    public const int PathSize = 1024;

    /// <summary>拍と秒の固定小数点の倍率 (2^31)。</summary>
    public const long BeatTimeFactor = 1L << 31;
    public const long SecTimeFactor = 1L << 31;

    public const ushort CoreEventSpaceId = 0;

    // 文字列の ID (末尾の 0 を含めない。比べるときは、受け取った文字列の 0 の手前までと比べる)
    public static ReadOnlySpan<byte> PluginFactoryId => "clap.plugin-factory"u8;
    public static ReadOnlySpan<byte> ExtAudioPorts => "clap.audio-ports"u8;
    public static ReadOnlySpan<byte> ExtNotePorts => "clap.note-ports"u8;
    public static ReadOnlySpan<byte> ExtParams => "clap.params"u8;
    public static ReadOnlySpan<byte> ExtState => "clap.state"u8;
    public static ReadOnlySpan<byte> ExtLatency => "clap.latency"u8;
    public static ReadOnlySpan<byte> ExtTail => "clap.tail"u8;
    public static ReadOnlySpan<byte> ExtGui => "clap.gui"u8;
    public static ReadOnlySpan<byte> ExtTimerSupport => "clap.timer-support"u8;
    public static ReadOnlySpan<byte> ExtLog => "clap.log"u8;
    public static ReadOnlySpan<byte> ExtThreadCheck => "clap.thread-check"u8;

    public static ReadOnlySpan<byte> WindowApiWin32 => "win32"u8;

    // preset-discovery と preset-load。古い名前 (_COMPAT) は、1.2.x の途中まで draft だったころのもの (中身は同じ)
    public static ReadOnlySpan<byte> PresetDiscoveryFactoryId => "clap.preset-discovery-factory/2"u8;
    public static ReadOnlySpan<byte> PresetDiscoveryFactoryIdCompat => "clap.preset-discovery-factory/draft-2"u8;
    public static ReadOnlySpan<byte> ExtPresetLoad => "clap.preset-load/2"u8;
    public static ReadOnlySpan<byte> ExtPresetLoadCompat => "clap.preset-load.draft/2"u8;

    public const uint PresetLocationFile = 0;
    public const uint PresetLocationPlugin = 1;

    // plugin-features.h
    public const string FeatureInstrument = "instrument";
    public const string FeatureAudioEffect = "audio-effect";
    public const string FeatureNoteEffect = "note-effect";
    public const string FeatureNoteDetector = "note-detector";
    public const string FeatureAnalyzer = "analyzer";
}

public enum ClapEventType : ushort
{
    NoteOn = 0,
    NoteOff = 1,
    NoteChoke = 2,
    NoteEnd = 3,
    NoteExpression = 4,
    ParamValue = 5,
    ParamMod = 6,
    ParamGestureBegin = 7,
    ParamGestureEnd = 8,
    Transport = 9,
    Midi = 10,
    MidiSysEx = 11,
    Midi2 = 12,
}

[Flags]
public enum ClapEventFlags : uint
{
    None = 0,
    IsLive = 1 << 0,
    DontRecord = 1 << 1,
}

public enum ClapProcessStatus
{
    Error = 0,
    Continue = 1,
    ContinueIfNotQuiet = 2,
    Tail = 3,
    Sleep = 4,
}

[Flags]
public enum ClapTransportFlags : uint
{
    None = 0,
    HasTempo = 1 << 0,
    HasBeatsTimeline = 1 << 1,
    HasSecondsTimeline = 1 << 2,
    HasTimeSignature = 1 << 3,
    IsPlaying = 1 << 4,
    IsRecording = 1 << 5,
    IsLoopActive = 1 << 6,
    IsWithinPreRoll = 1 << 7,
}

[Flags]
public enum ClapNoteDialect : uint
{
    None = 0,
    Clap = 1 << 0,
    Midi = 1 << 1,
    MidiMpe = 1 << 2,
    Midi2 = 1 << 3,
}

[Flags]
public enum ClapAudioPortFlags : uint
{
    None = 0,
    IsMain = 1 << 0,
    Supports64Bits = 1 << 1,
    Prefers64Bits = 1 << 2,
    RequiresCommonSampleSize = 1 << 3,
}

[Flags]
public enum ClapParamFlags : uint
{
    None = 0,
    IsStepped = 1 << 0,
    IsPeriodic = 1 << 1,
    IsHidden = 1 << 2,
    IsReadonly = 1 << 3,
    IsBypass = 1 << 4,
    IsAutomatable = 1 << 5,
    IsEnum = 1 << 16,
}

[Flags]
public enum ClapParamRescanFlags : uint
{
    None = 0,
    Values = 1 << 0,
    Text = 1 << 1,
    Info = 1 << 2,
    All = 1 << 3,
}

[Flags]
public enum ClapPresetFlags : uint
{
    None = 0,
    IsFactoryContent = 1 << 0,
    IsUserContent = 1 << 1,
    IsDemoContent = 1 << 2,
    IsFavorite = 1 << 3,
}

public enum ClapLogSeverity
{
    Debug = 0,
    Info = 1,
    Warning = 2,
    Error = 3,
    Fatal = 4,
    HostMisbehaving = 5,
    PluginMisbehaving = 6,
}

// ---- 本体 ----

[StructLayout(LayoutKind.Sequential)]
public struct ClapVersion
{
    public uint Major;
    public uint Minor;
    public uint Revision;

    public static ClapVersion Current => new() { Major = ClapConstants.VersionMajor, Minor = ClapConstants.VersionMinor, Revision = ClapConstants.VersionRevision };

    /// <summary>clap_version_is_compatible: 1.0 より前の版 (試作の版) とは互換がない。</summary>
    public readonly bool IsCompatible => Major >= 1;
}

[StructLayout(LayoutKind.Sequential)]
public unsafe struct ClapPluginEntry
{
    public ClapVersion ClapVersion;
    public delegate* unmanaged[Cdecl]<byte*, byte> Init;
    public delegate* unmanaged[Cdecl]<void> Deinit;
    public delegate* unmanaged[Cdecl]<byte*, void*> GetFactory;
}

[StructLayout(LayoutKind.Sequential)]
public unsafe struct ClapPluginFactory
{
    public delegate* unmanaged[Cdecl]<ClapPluginFactory*, uint> GetPluginCount;
    public delegate* unmanaged[Cdecl]<ClapPluginFactory*, uint, ClapPluginDescriptor*> GetPluginDescriptor;
    public delegate* unmanaged[Cdecl]<ClapPluginFactory*, ClapNativeHost*, byte*, ClapNativePlugin*> CreatePlugin;
}

[StructLayout(LayoutKind.Sequential)]
public unsafe struct ClapPluginDescriptor
{
    public ClapVersion ClapVersion;
    public byte* Id;
    public byte* Name;
    public byte* Vendor;
    public byte* Url;
    public byte* ManualUrl;
    public byte* SupportUrl;
    public byte* Version;
    public byte* Description;
    /// <summary>文字列の配列。最後は null。</summary>
    public byte** Features;
}

/// <summary>clap_host_t。</summary>
[StructLayout(LayoutKind.Sequential)]
public unsafe struct ClapNativeHost
{
    public ClapVersion ClapVersion;
    public void* HostData;
    public byte* Name;
    public byte* Vendor;
    public byte* Url;
    public byte* Version;
    public delegate* unmanaged[Cdecl]<ClapNativeHost*, byte*, void*> GetExtension;
    public delegate* unmanaged[Cdecl]<ClapNativeHost*, void> RequestRestart;
    public delegate* unmanaged[Cdecl]<ClapNativeHost*, void> RequestProcess;
    public delegate* unmanaged[Cdecl]<ClapNativeHost*, void> RequestCallback;
}

/// <summary>clap_plugin_t。</summary>
[StructLayout(LayoutKind.Sequential)]
public unsafe struct ClapNativePlugin
{
    public ClapPluginDescriptor* Desc;
    public void* PluginData;
    public delegate* unmanaged[Cdecl]<ClapNativePlugin*, byte> Init;
    public delegate* unmanaged[Cdecl]<ClapNativePlugin*, void> Destroy;
    public delegate* unmanaged[Cdecl]<ClapNativePlugin*, double, uint, uint, byte> Activate;
    public delegate* unmanaged[Cdecl]<ClapNativePlugin*, void> Deactivate;
    public delegate* unmanaged[Cdecl]<ClapNativePlugin*, byte> StartProcessing;
    public delegate* unmanaged[Cdecl]<ClapNativePlugin*, void> StopProcessing;
    public delegate* unmanaged[Cdecl]<ClapNativePlugin*, void> Reset;
    public delegate* unmanaged[Cdecl]<ClapNativePlugin*, ClapProcess*, int> Process;
    public delegate* unmanaged[Cdecl]<ClapNativePlugin*, byte*, void*> GetExtension;
    public delegate* unmanaged[Cdecl]<ClapNativePlugin*, void> OnMainThread;
}

[StructLayout(LayoutKind.Sequential)]
public unsafe struct ClapAudioBuffer
{
    public float** Data32;
    public double** Data64;
    public uint ChannelCount;
    public uint Latency;
    public ulong ConstantMask;
}

[StructLayout(LayoutKind.Sequential)]
public unsafe struct ClapProcess
{
    public long SteadyTime;
    public uint FramesCount;
    public ClapEventTransport* Transport;
    public ClapAudioBuffer* AudioInputs;
    public ClapAudioBuffer* AudioOutputs;
    public uint AudioInputsCount;
    public uint AudioOutputsCount;
    public ClapInputEvents* InEvents;
    public ClapOutputEvents* OutEvents;
}

// ---- イベント ----

[StructLayout(LayoutKind.Sequential)]
public struct ClapEventHeader
{
    public uint Size;
    public uint Time;
    public ushort SpaceId;
    public ClapEventType Type;
    public ClapEventFlags Flags;
}

[StructLayout(LayoutKind.Sequential)]
public struct ClapEventNote
{
    public ClapEventHeader Header;
    public int NoteId;
    public short PortIndex;
    public short Channel;
    public short Key;
    public double Velocity;
}

[StructLayout(LayoutKind.Sequential)]
public unsafe struct ClapEventParamValue
{
    public ClapEventHeader Header;
    public uint ParamId;
    public void* Cookie;
    public int NoteId;
    public short PortIndex;
    public short Channel;
    public short Key;
    public double Value;
}

[StructLayout(LayoutKind.Sequential)]
public struct ClapEventParamGesture
{
    public ClapEventHeader Header;
    public uint ParamId;
}

[StructLayout(LayoutKind.Sequential)]
public struct ClapEventTransport
{
    public ClapEventHeader Header;
    public ClapTransportFlags Flags;
    public long SongPosBeats;
    public long SongPosSeconds;
    public double Tempo;
    public double TempoInc;
    public long LoopStartBeats;
    public long LoopEndBeats;
    public long LoopStartSeconds;
    public long LoopEndSeconds;
    public long BarStart;
    public int BarNumber;
    public ushort TimeSigNumerator;
    public ushort TimeSigDenominator;
}

[StructLayout(LayoutKind.Sequential)]
public unsafe struct ClapEventMidi
{
    public ClapEventHeader Header;
    public ushort PortIndex;
    public fixed byte Data[3];
}

[StructLayout(LayoutKind.Sequential)]
public unsafe struct ClapEventMidiSysEx
{
    public ClapEventHeader Header;
    public ushort PortIndex;
    public byte* Buffer;
    public uint Size;
}

[StructLayout(LayoutKind.Sequential)]
public unsafe struct ClapInputEvents
{
    public void* Ctx;
    public delegate* unmanaged[Cdecl]<ClapInputEvents*, uint> Size;
    public delegate* unmanaged[Cdecl]<ClapInputEvents*, uint, ClapEventHeader*> Get;
}

[StructLayout(LayoutKind.Sequential)]
public unsafe struct ClapOutputEvents
{
    public void* Ctx;
    public delegate* unmanaged[Cdecl]<ClapOutputEvents*, ClapEventHeader*, byte> TryPush;
}

// ---- ストリーム ----

[StructLayout(LayoutKind.Sequential)]
public unsafe struct ClapIStream
{
    public void* Ctx;
    public delegate* unmanaged[Cdecl]<ClapIStream*, void*, ulong, long> Read;
}

[StructLayout(LayoutKind.Sequential)]
public unsafe struct ClapOStream
{
    public void* Ctx;
    public delegate* unmanaged[Cdecl]<ClapOStream*, void*, ulong, long> Write;
}

// ---- プラグイン側の拡張 ----

[StructLayout(LayoutKind.Sequential)]
public unsafe struct ClapAudioPortInfo
{
    public uint Id;
    public fixed byte Name[ClapConstants.NameSize];
    public ClapAudioPortFlags Flags;
    public uint ChannelCount;
    public byte* PortType;
    public uint InPlacePair;
}

[StructLayout(LayoutKind.Sequential)]
public unsafe struct ClapPluginAudioPorts
{
    public delegate* unmanaged[Cdecl]<ClapNativePlugin*, byte, uint> Count;
    public delegate* unmanaged[Cdecl]<ClapNativePlugin*, uint, byte, ClapAudioPortInfo*, byte> Get;
}

[StructLayout(LayoutKind.Sequential)]
public unsafe struct ClapNotePortInfo
{
    public uint Id;
    public ClapNoteDialect SupportedDialects;
    public ClapNoteDialect PreferredDialect;
    public fixed byte Name[ClapConstants.NameSize];
}

[StructLayout(LayoutKind.Sequential)]
public unsafe struct ClapPluginNotePorts
{
    public delegate* unmanaged[Cdecl]<ClapNativePlugin*, byte, uint> Count;
    public delegate* unmanaged[Cdecl]<ClapNativePlugin*, uint, byte, ClapNotePortInfo*, byte> Get;
}

[StructLayout(LayoutKind.Sequential)]
public unsafe struct ClapParamInfo
{
    public uint Id;
    public ClapParamFlags Flags;
    public void* Cookie;
    public fixed byte Name[ClapConstants.NameSize];
    public fixed byte Module[ClapConstants.PathSize];
    public double MinValue;
    public double MaxValue;
    public double DefaultValue;
}

[StructLayout(LayoutKind.Sequential)]
public unsafe struct ClapPluginParams
{
    public delegate* unmanaged[Cdecl]<ClapNativePlugin*, uint> Count;
    public delegate* unmanaged[Cdecl]<ClapNativePlugin*, uint, ClapParamInfo*, byte> GetInfo;
    public delegate* unmanaged[Cdecl]<ClapNativePlugin*, uint, double*, byte> GetValue;
    public delegate* unmanaged[Cdecl]<ClapNativePlugin*, uint, double, byte*, uint, byte> ValueToText;
    public delegate* unmanaged[Cdecl]<ClapNativePlugin*, uint, byte*, double*, byte> TextToValue;
    public delegate* unmanaged[Cdecl]<ClapNativePlugin*, ClapInputEvents*, ClapOutputEvents*, void> Flush;
}

[StructLayout(LayoutKind.Sequential)]
public unsafe struct ClapPluginState
{
    public delegate* unmanaged[Cdecl]<ClapNativePlugin*, ClapOStream*, byte> Save;
    public delegate* unmanaged[Cdecl]<ClapNativePlugin*, ClapIStream*, byte> Load;
}

[StructLayout(LayoutKind.Sequential)]
public unsafe struct ClapPluginLatency
{
    public delegate* unmanaged[Cdecl]<ClapNativePlugin*, uint> Get;
}

[StructLayout(LayoutKind.Sequential)]
public unsafe struct ClapPluginTail
{
    public delegate* unmanaged[Cdecl]<ClapNativePlugin*, uint> Get;
}

[StructLayout(LayoutKind.Sequential)]
public unsafe struct ClapWindow
{
    public byte* Api;
    /// <summary>union { cocoa, x11, win32, ptr }。Windows では HWND。</summary>
    public void* Handle;
}

[StructLayout(LayoutKind.Sequential)]
public struct ClapGuiResizeHints
{
    public byte CanResizeHorizontally;
    public byte CanResizeVertically;
    public byte PreserveAspectRatio;
    public uint AspectRatioWidth;
    public uint AspectRatioHeight;
}

[StructLayout(LayoutKind.Sequential)]
public unsafe struct ClapPluginGui
{
    public delegate* unmanaged[Cdecl]<ClapNativePlugin*, byte*, byte, byte> IsApiSupported;
    public delegate* unmanaged[Cdecl]<ClapNativePlugin*, byte**, byte*, byte> GetPreferredApi;
    public delegate* unmanaged[Cdecl]<ClapNativePlugin*, byte*, byte, byte> Create;
    public delegate* unmanaged[Cdecl]<ClapNativePlugin*, void> Destroy;
    public delegate* unmanaged[Cdecl]<ClapNativePlugin*, double, byte> SetScale;
    public delegate* unmanaged[Cdecl]<ClapNativePlugin*, uint*, uint*, byte> GetSize;
    public delegate* unmanaged[Cdecl]<ClapNativePlugin*, byte> CanResize;
    public delegate* unmanaged[Cdecl]<ClapNativePlugin*, ClapGuiResizeHints*, byte> GetResizeHints;
    public delegate* unmanaged[Cdecl]<ClapNativePlugin*, uint*, uint*, byte> AdjustSize;
    public delegate* unmanaged[Cdecl]<ClapNativePlugin*, uint, uint, byte> SetSize;
    public delegate* unmanaged[Cdecl]<ClapNativePlugin*, ClapWindow*, byte> SetParent;
    public delegate* unmanaged[Cdecl]<ClapNativePlugin*, ClapWindow*, byte> SetTransient;
    public delegate* unmanaged[Cdecl]<ClapNativePlugin*, byte*, void> SuggestTitle;
    public delegate* unmanaged[Cdecl]<ClapNativePlugin*, byte> Show;
    public delegate* unmanaged[Cdecl]<ClapNativePlugin*, byte> Hide;
}

[StructLayout(LayoutKind.Sequential)]
public unsafe struct ClapPluginTimerSupport
{
    public delegate* unmanaged[Cdecl]<ClapNativePlugin*, uint, void> OnTimer;
}

[StructLayout(LayoutKind.Sequential)]
public unsafe struct ClapPluginPresetLoad
{
    public delegate* unmanaged[Cdecl]<ClapNativePlugin*, uint, byte*, byte*, byte> FromLocation;
}

// ---- preset-discovery (ファクトリー) ----

[StructLayout(LayoutKind.Sequential)]
public unsafe struct ClapUniversalPluginId
{
    public byte* Abi;
    public byte* Id;
}

[StructLayout(LayoutKind.Sequential)]
public unsafe struct ClapPresetDiscoveryMetadataReceiver
{
    public void* ReceiverData;
    public delegate* unmanaged[Cdecl]<ClapPresetDiscoveryMetadataReceiver*, int, byte*, void> OnError;
    public delegate* unmanaged[Cdecl]<ClapPresetDiscoveryMetadataReceiver*, byte*, byte*, byte> BeginPreset;
    public delegate* unmanaged[Cdecl]<ClapPresetDiscoveryMetadataReceiver*, ClapUniversalPluginId*, void> AddPluginId;
    public delegate* unmanaged[Cdecl]<ClapPresetDiscoveryMetadataReceiver*, byte*, void> SetSoundpackId;
    public delegate* unmanaged[Cdecl]<ClapPresetDiscoveryMetadataReceiver*, uint, void> SetFlags;
    public delegate* unmanaged[Cdecl]<ClapPresetDiscoveryMetadataReceiver*, byte*, void> AddCreator;
    public delegate* unmanaged[Cdecl]<ClapPresetDiscoveryMetadataReceiver*, byte*, void> SetDescription;
    public delegate* unmanaged[Cdecl]<ClapPresetDiscoveryMetadataReceiver*, ulong, ulong, void> SetTimestamps;
    public delegate* unmanaged[Cdecl]<ClapPresetDiscoveryMetadataReceiver*, byte*, void> AddFeature;
    public delegate* unmanaged[Cdecl]<ClapPresetDiscoveryMetadataReceiver*, byte*, byte*, void> AddExtraInfo;
}

[StructLayout(LayoutKind.Sequential)]
public unsafe struct ClapPresetDiscoveryFiletype
{
    public byte* Name;
    public byte* Description;
    /// <summary>先頭の . なし。null か空なら、すべてのファイル。</summary>
    public byte* FileExtension;
}

[StructLayout(LayoutKind.Sequential)]
public unsafe struct ClapPresetDiscoveryLocation
{
    public ClapPresetFlags Flags;
    public byte* Name;
    public uint Kind;
    /// <summary>FILE ならパス (ディレクトリかファイル)。PLUGIN なら null。</summary>
    public byte* Location;
}

[StructLayout(LayoutKind.Sequential)]
public unsafe struct ClapPresetDiscoverySoundpack
{
    public ClapPresetFlags Flags;
    public byte* Id;
    public byte* Name;
    public byte* Description;
    public byte* HomepageUrl;
    public byte* Vendor;
    public byte* ImagePath;
    public ulong ReleaseTimestamp;
}

[StructLayout(LayoutKind.Sequential)]
public unsafe struct ClapPresetDiscoveryProviderDescriptor
{
    public ClapVersion ClapVersion;
    public byte* Id;
    public byte* Name;
    public byte* Vendor;
}

[StructLayout(LayoutKind.Sequential)]
public unsafe struct ClapPresetDiscoveryProvider
{
    public ClapPresetDiscoveryProviderDescriptor* Desc;
    public void* ProviderData;
    public delegate* unmanaged[Cdecl]<ClapPresetDiscoveryProvider*, byte> Init;
    public delegate* unmanaged[Cdecl]<ClapPresetDiscoveryProvider*, void> Destroy;
    public delegate* unmanaged[Cdecl]<ClapPresetDiscoveryProvider*, uint, byte*, ClapPresetDiscoveryMetadataReceiver*, byte> GetMetadata;
    public delegate* unmanaged[Cdecl]<ClapPresetDiscoveryProvider*, byte*, void*> GetExtension;
}

[StructLayout(LayoutKind.Sequential)]
public unsafe struct ClapPresetDiscoveryIndexer
{
    public ClapVersion ClapVersion;
    public byte* Name;
    public byte* Vendor;
    public byte* Url;
    public byte* Version;
    public void* IndexerData;
    public delegate* unmanaged[Cdecl]<ClapPresetDiscoveryIndexer*, ClapPresetDiscoveryFiletype*, byte> DeclareFiletype;
    public delegate* unmanaged[Cdecl]<ClapPresetDiscoveryIndexer*, ClapPresetDiscoveryLocation*, byte> DeclareLocation;
    public delegate* unmanaged[Cdecl]<ClapPresetDiscoveryIndexer*, ClapPresetDiscoverySoundpack*, byte> DeclareSoundpack;
    public delegate* unmanaged[Cdecl]<ClapPresetDiscoveryIndexer*, byte*, void*> GetExtension;
}

[StructLayout(LayoutKind.Sequential)]
public unsafe struct ClapPresetDiscoveryFactory
{
    public delegate* unmanaged[Cdecl]<ClapPresetDiscoveryFactory*, uint> Count;
    public delegate* unmanaged[Cdecl]<ClapPresetDiscoveryFactory*, uint, ClapPresetDiscoveryProviderDescriptor*> GetDescriptor;
    public delegate* unmanaged[Cdecl]<ClapPresetDiscoveryFactory*, ClapPresetDiscoveryIndexer*, byte*, ClapPresetDiscoveryProvider*> Create;
}

// ---- ホスト側の拡張 ----

[StructLayout(LayoutKind.Sequential)]
public unsafe struct ClapHostPresetLoad
{
    public delegate* unmanaged[Cdecl]<ClapNativeHost*, uint, byte*, byte*, int, byte*, void> OnError;
    public delegate* unmanaged[Cdecl]<ClapNativeHost*, uint, byte*, byte*, void> Loaded;
}

[StructLayout(LayoutKind.Sequential)]
public unsafe struct ClapHostLog
{
    public delegate* unmanaged[Cdecl]<ClapNativeHost*, int, byte*, void> Log;
}

[StructLayout(LayoutKind.Sequential)]
public unsafe struct ClapHostThreadCheck
{
    public delegate* unmanaged[Cdecl]<ClapNativeHost*, byte> IsMainThread;
    public delegate* unmanaged[Cdecl]<ClapNativeHost*, byte> IsAudioThread;
}

[StructLayout(LayoutKind.Sequential)]
public unsafe struct ClapHostParams
{
    public delegate* unmanaged[Cdecl]<ClapNativeHost*, uint, void> Rescan;
    public delegate* unmanaged[Cdecl]<ClapNativeHost*, uint, uint, void> Clear;
    public delegate* unmanaged[Cdecl]<ClapNativeHost*, void> RequestFlush;
}

[StructLayout(LayoutKind.Sequential)]
public unsafe struct ClapHostLatency
{
    public delegate* unmanaged[Cdecl]<ClapNativeHost*, void> Changed;
}

[StructLayout(LayoutKind.Sequential)]
public unsafe struct ClapHostTail
{
    public delegate* unmanaged[Cdecl]<ClapNativeHost*, void> Changed;
}

[StructLayout(LayoutKind.Sequential)]
public unsafe struct ClapHostState
{
    public delegate* unmanaged[Cdecl]<ClapNativeHost*, void> MarkDirty;
}

[StructLayout(LayoutKind.Sequential)]
public unsafe struct ClapHostGui
{
    public delegate* unmanaged[Cdecl]<ClapNativeHost*, void> ResizeHintsChanged;
    public delegate* unmanaged[Cdecl]<ClapNativeHost*, uint, uint, byte> RequestResize;
    public delegate* unmanaged[Cdecl]<ClapNativeHost*, byte> RequestShow;
    public delegate* unmanaged[Cdecl]<ClapNativeHost*, byte> RequestHide;
    public delegate* unmanaged[Cdecl]<ClapNativeHost*, byte, void> Closed;
}

[StructLayout(LayoutKind.Sequential)]
public unsafe struct ClapHostTimerSupport
{
    public delegate* unmanaged[Cdecl]<ClapNativeHost*, uint, uint*, byte> RegisterTimer;
    public delegate* unmanaged[Cdecl]<ClapNativeHost*, uint, byte> UnregisterTimer;
}

[StructLayout(LayoutKind.Sequential)]
public unsafe struct ClapHostAudioPorts
{
    public delegate* unmanaged[Cdecl]<ClapNativeHost*, uint, byte> IsRescanFlagSupported;
    public delegate* unmanaged[Cdecl]<ClapNativeHost*, uint, void> Rescan;
}

[StructLayout(LayoutKind.Sequential)]
public unsafe struct ClapHostNotePorts
{
    public delegate* unmanaged[Cdecl]<ClapNativeHost*, uint> SupportedDialects;
    public delegate* unmanaged[Cdecl]<ClapNativeHost*, uint, void> Rescan;
}
