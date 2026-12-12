// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Tumiki.Dx.Interop;

// DX / DXi (DirectShow のフィルター) を動かすための、ホスト側のフィルター・ピン・アロケーター・サンプル。
// DirectShow のフィルターグラフ (quartz) は使わず、プラグインのピンと自前のピンを直接つなぐ。
// ブロックごとに、送り側のピンからプラグインの入力ピンへサンプルを渡し (IMemInputPin.Receive)、プラグインは同じ呼び出しの中で
// 出力ピンから受け側のピンへ結果を渡す (SDK の見本のホストと同じく、すべて同じスレッドで同期して進む)。

/// <summary>メディアタイプ (32bit float の WAVEFORMATEX) を作る・写す・捨てる。</summary>
internal static unsafe class DxMediaTypes
{
    /// <summary>32bit float の音のメディアタイプ。Format は CoTaskMemAlloc したもので、<see cref="Free"/> で捨てる。</summary>
    public static AmMediaType CreateFloat(int sampleRate, int channels, Guid subType)
    {
        var wfx = (WaveFormatEx*)Native.CoTaskMemAlloc((nuint)sizeof(WaveFormatEx));
        *wfx = new WaveFormatEx
        {
            FormatTag = WaveFormatEx.WAVE_FORMAT_IEEE_FLOAT,
            Channels = (ushort)channels,
            SamplesPerSec = (uint)sampleRate,
            BlockAlign = (ushort)(channels * sizeof(float)),
            AvgBytesPerSec = (uint)(sampleRate * channels * sizeof(float)),
            BitsPerSample = 32,
            Size = 0,
        };
        return new AmMediaType
        {
            MajorType = DxGuids.MEDIATYPE_Audio,
            SubType = subType,
            FixedSizeSamples = 1,
            TemporalCompression = 0,
            SampleSize = (uint)(channels * sizeof(float)),
            FormatType = DxGuids.FORMAT_WaveFormatEx,
            FormatSize = (uint)sizeof(WaveFormatEx),
            Format = (nint)wfx,
        };
    }

    /// <summary>src を dst へ写す (Format は新しく確保する)。</summary>
    public static void Copy(AmMediaType* dst, in AmMediaType src)
    {
        *dst = src;
        dst->Unk = 0;
        if (src.Format != 0 && src.FormatSize > 0)
        {
            dst->Format = Native.CoTaskMemAlloc(src.FormatSize);
            Buffer.MemoryCopy((void*)src.Format, (void*)dst->Format, src.FormatSize, src.FormatSize);
        }
        else
        {
            dst->Format = 0;
            dst->FormatSize = 0;
        }
        if (src.Unk != 0)
        {
            dst->Unk = src.Unk;
            Com.AddRef(src.Unk);
        }
    }

    public static void Free(ref AmMediaType mt)
    {
        if (mt.Format != 0) Native.CoTaskMemFree(mt.Format);
        if (mt.Unk != 0) Com.Release(mt.Unk);
        mt.Format = 0;
        mt.FormatSize = 0;
        mt.Unk = 0;
    }

    /// <summary>32bit float の音か (サブタイプは PCM と IEEE_FLOAT の両方を受ける。Cakewalk の決まりは PCM + WAVE_FORMAT_IEEE_FLOAT)。</summary>
    public static bool IsFloatAudio(AmMediaType* mt, out int channels, out int sampleRate)
    {
        channels = 0;
        sampleRate = 0;
        if (mt == null || mt->MajorType != DxGuids.MEDIATYPE_Audio) return false;
        if (mt->FormatType != DxGuids.FORMAT_WaveFormatEx || mt->Format == 0 || mt->FormatSize < 16) return false;
        var wfx = (WaveFormatEx*)mt->Format;
        if (wfx->BitsPerSample != 32 || wfx->Channels == 0) return false;
        var isFloat = wfx->FormatTag == WaveFormatEx.WAVE_FORMAT_IEEE_FLOAT
            || (wfx->FormatTag == 0xFFFE && mt->FormatSize >= 40 && *(Guid*)((byte*)wfx + 24) == DxGuids.MEDIASUBTYPE_IEEE_FLOAT);
        if (!isFloat) return false;
        channels = wfx->Channels;
        sampleRate = (int)wfx->SamplesPerSec;
        return true;
    }
}

/// <summary>IMediaSample。アロケーターが作って使い回す。参照が 0 になると、アロケーターへ戻る。</summary>
internal sealed unsafe class DxMediaSample : HostComObject
{
    static readonly nint s_vtable = BuildVtable(
        (nint)(delegate* unmanaged[Stdcall]<nint, byte**, int>)&GetPointer,
        (nint)(delegate* unmanaged[Stdcall]<nint, int>)&GetSize,
        (nint)(delegate* unmanaged[Stdcall]<nint, long*, long*, int>)&GetTime,
        (nint)(delegate* unmanaged[Stdcall]<nint, long*, long*, int>)&SetTime,
        (nint)(delegate* unmanaged[Stdcall]<nint, int>)&IsSyncPoint,
        (nint)(delegate* unmanaged[Stdcall]<nint, int, int>)&SetSyncPoint,
        (nint)(delegate* unmanaged[Stdcall]<nint, int>)&IsPreroll,
        (nint)(delegate* unmanaged[Stdcall]<nint, int, int>)&SetPreroll,
        (nint)(delegate* unmanaged[Stdcall]<nint, int>)&GetActualDataLength,
        (nint)(delegate* unmanaged[Stdcall]<nint, int, int>)&SetActualDataLength,
        (nint)(delegate* unmanaged[Stdcall]<nint, nint*, int>)&GetMediaType,
        (nint)(delegate* unmanaged[Stdcall]<nint, nint, int>)&SetMediaType,
        (nint)(delegate* unmanaged[Stdcall]<nint, int>)&IsDiscontinuity,
        (nint)(delegate* unmanaged[Stdcall]<nint, int, int>)&SetDiscontinuity,
        (nint)(delegate* unmanaged[Stdcall]<nint, long*, long*, int>)&GetMediaTime,
        (nint)(delegate* unmanaged[Stdcall]<nint, long*, long*, int>)&SetMediaTime);

    const int VFW_E_SAMPLE_TIME_NOT_SET = unchecked((int)0x80040249);
    const int VFW_E_MEDIA_TIME_NOT_SET = unchecked((int)0x80040251);
    const int VFW_S_NO_STOP_TIME = 0x00040270;

    readonly DxAllocator _owner;
    readonly byte* _memory;
    readonly byte* _data;
    readonly int _size;
    int _actual;
    long _start;
    long _end;
    int _timeFlags; // 1: 始まりあり、2: 終わりあり
    bool _sync;
    bool _preroll;
    bool _discontinuity;

    /// <summary>アロケーターから貸し出し中か。</summary>
    internal volatile bool InUse;

    public DxMediaSample(DxAllocator owner, int size, int prefix, int align) : base((DxGuids.IID_IMediaSample, s_vtable))
    {
        _owner = owner;
        _size = size;
        align = Math.Max(16, align);
        _memory = (byte*)NativeMemory.AlignedAlloc((nuint)(size + prefix + align), (nuint)align);
        NativeMemory.Clear(_memory, (nuint)(size + prefix + align));
        _data = _memory + prefix;
    }

    public byte* Data => _data;

    public int Size => _size;

    /// <summary>貸し出す前に、印と参照の数を戻す。</summary>
    internal void Lend()
    {
        ResetRefCount(1);
        _actual = 0;
        _timeFlags = 0;
        _sync = false;
        _preroll = false;
        _discontinuity = false;
        InUse = true;
    }

    /// <summary>ホストが作るサンプル (送り側のピンからプラグインへ渡す) の中身の情報を付ける。</summary>
    internal void SetInfo(int actualBytes, long start, long end, bool discontinuity)
    {
        _actual = Math.Min(actualBytes, _size);
        _start = start;
        _end = end;
        _timeFlags = 3;
        _sync = true;
        _discontinuity = discontinuity;
    }

    protected override void OnFinalRelease() => InUse = false;

    protected override void DisposeCore() => NativeMemory.AlignedFree(_memory);

    static DxMediaSample S(nint self) => Self<DxMediaSample>(self);

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int GetPointer(nint self, byte** buffer)
    {
        if (buffer == null) return HResult.E_POINTER;
        *buffer = S(self)._data;
        return HResult.S_OK;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int GetSize(nint self) => S(self)._size;

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int GetTime(nint self, long* start, long* end)
    {
        var s = S(self);
        if ((s._timeFlags & 1) == 0) return VFW_E_SAMPLE_TIME_NOT_SET;
        if (start != null) *start = s._start;
        if ((s._timeFlags & 2) == 0)
        {
            if (end != null) *end = s._start + 1;
            return VFW_S_NO_STOP_TIME;
        }
        if (end != null) *end = s._end;
        return HResult.S_OK;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int SetTime(nint self, long* start, long* end)
    {
        var s = S(self);
        s._timeFlags = 0;
        if (start != null)
        {
            s._start = *start;
            s._timeFlags |= 1;
        }
        if (end != null)
        {
            s._end = *end;
            s._timeFlags |= 2;
        }
        return HResult.S_OK;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int IsSyncPoint(nint self) => S(self)._sync ? HResult.S_OK : HResult.S_FALSE;

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int SetSyncPoint(nint self, int value)
    {
        S(self)._sync = value != 0;
        return HResult.S_OK;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int IsPreroll(nint self) => S(self)._preroll ? HResult.S_OK : HResult.S_FALSE;

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int SetPreroll(nint self, int value)
    {
        S(self)._preroll = value != 0;
        return HResult.S_OK;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int GetActualDataLength(nint self) => S(self)._actual;

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int SetActualDataLength(nint self, int length)
    {
        var s = S(self);
        if (length < 0 || length > s._size) return HResult.E_INVALIDARG;
        s._actual = length;
        return HResult.S_OK;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int GetMediaType(nint self, nint* type)
    {
        // メディアタイプは途中で変えない (S_FALSE = 前と同じ)
        if (type != null) *type = 0;
        return HResult.S_FALSE;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int SetMediaType(nint self, nint type) => HResult.S_OK;

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int IsDiscontinuity(nint self) => S(self)._discontinuity ? HResult.S_OK : HResult.S_FALSE;

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int SetDiscontinuity(nint self, int value)
    {
        S(self)._discontinuity = value != 0;
        return HResult.S_OK;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int GetMediaTime(nint self, long* start, long* end) => VFW_E_MEDIA_TIME_NOT_SET;

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int SetMediaTime(nint self, long* start, long* end) => HResult.S_OK;
}

/// <summary>
/// IMemAllocator。送り側のピンと、プラグインの出力ピンのすべてで共用する (SDK の見本のホストと同じ)。
/// サンプルは Commit (エンジンを動かす前、画面スレッド) で作り、オーディオスレッドでは貸し出すだけにする。
/// </summary>
internal sealed unsafe class DxAllocator : HostComObject
{
    static readonly nint s_vtable = BuildVtable(
        (nint)(delegate* unmanaged[Stdcall]<nint, AllocatorProperties*, AllocatorProperties*, int>)&SetProperties,
        (nint)(delegate* unmanaged[Stdcall]<nint, AllocatorProperties*, int>)&GetProperties,
        (nint)(delegate* unmanaged[Stdcall]<nint, int>)&Commit,
        (nint)(delegate* unmanaged[Stdcall]<nint, int>)&Decommit,
        (nint)(delegate* unmanaged[Stdcall]<nint, nint*, long*, long*, uint, int>)&GetBuffer,
        (nint)(delegate* unmanaged[Stdcall]<nint, nint, int>)&ReleaseBuffer);

    const int VFW_E_TIMEOUT = unchecked((int)0x8004022E);

    // 最低限の数。送り側の 1 つと、出力ピンごとに 1 つずつ同時に借りる。プラグインが少し持っていても足りるよう、多めにする
    const int MinBuffers = 16;

    readonly int _minBytes;
    AllocatorProperties _props;
    DxMediaSample[] _samples = [];
    volatile bool _committed;

    /// <param name="minBytes">1 つのサンプルの最低の大きさ (最大のブロック × 最大のチャンネル数)。</param>
    public DxAllocator(int minBytes) : base((DxGuids.IID_IMemAllocator, s_vtable))
    {
        _minBytes = minBytes;
        _props = new AllocatorProperties { Buffers = MinBuffers, BufferSize = minBytes, Align = 16, Prefix = 0 };
    }

    public bool IsCommitted => _committed;

    /// <summary>プラグインの入力ピンが求める大きさなどを、これまでの分と合わせる (GetAllocatorRequirements の結果)。</summary>
    public void Request(in AllocatorProperties request)
    {
        _props.Buffers = Math.Max(_props.Buffers, request.Buffers);
        _props.BufferSize = Math.Max(_props.BufferSize, request.BufferSize);
        _props.Align = Math.Max(_props.Align, Math.Max(1, request.Align));
        _props.Prefix = Math.Max(_props.Prefix, Math.Max(0, request.Prefix));
    }

    /// <summary>サンプルを用意して、貸し出せるようにする (オーディオスレッドの外で呼ぶ)。</summary>
    public void CommitCore()
    {
        var needed = Math.Max(_props.Buffers, MinBuffers);
        var size = Math.Max(_props.BufferSize, _minBytes);
        if (_samples.Length != needed || _samples.Length == 0 || _samples[0].Size < size)
        {
            if (!_samples.Any(s => s.InUse))
            {
                foreach (var s in _samples) s.Dispose();
                _samples = [.. Enumerable.Range(0, needed).Select(_ => new DxMediaSample(this, size, _props.Prefix, _props.Align))];
            }
        }
        _committed = true;
    }

    /// <summary>空いているサンプルを貸す (参照 1)。空きがなければ null。</summary>
    public DxMediaSample? Lend()
    {
        if (!_committed) return null;
        foreach (var s in _samples)
        {
            if (s.InUse) continue;
            s.Lend();
            return s;
        }
        return null;
    }

    protected override void DisposeCore()
    {
        foreach (var s in _samples) s.Dispose();
        _samples = [];
    }

    static DxAllocator A(nint self) => Self<DxAllocator>(self);

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int SetProperties(nint self, AllocatorProperties* request, AllocatorProperties* actual)
    {
        if (request == null || actual == null) return HResult.E_POINTER;
        var a = A(self);
        // 求められた分を、これまでの分と合わせて大きい方にする (複数のピンで共用するため)
        a._props.Buffers = Math.Max(a._props.Buffers, request->Buffers);
        a._props.BufferSize = Math.Max(a._props.BufferSize, request->BufferSize);
        a._props.Align = Math.Max(a._props.Align, Math.Max(1, request->Align));
        a._props.Prefix = Math.Max(a._props.Prefix, Math.Max(0, request->Prefix));
        *actual = a._props;
        if (a._committed) a.CommitCore();
        return HResult.S_OK;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int GetProperties(nint self, AllocatorProperties* actual)
    {
        if (actual == null) return HResult.E_POINTER;
        *actual = A(self)._props;
        return HResult.S_OK;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int Commit(nint self)
    {
        try
        {
            A(self).CommitCore();
            return HResult.S_OK;
        }
        catch
        {
            return HResult.E_OUTOFMEMORY;
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int Decommit(nint self)
    {
        // 作ったサンプルは残す (次の Commit で使い回す。オーディオスレッドで作り直さないため)
        A(self)._committed = false;
        return HResult.S_OK;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int GetBuffer(nint self, nint* sample, long* start, long* end, uint flags)
    {
        if (sample == null) return HResult.E_POINTER;
        *sample = 0;
        var a = A(self);
        if (!a._committed) return HResult.VFW_E_NOT_COMMITTED;
        var s = a.Lend();
        if (s == null) return VFW_E_TIMEOUT;
        *sample = s.Pointer();
        return HResult.S_OK;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int ReleaseBuffer(nint self, nint sample)
    {
        foreach (var s in A(self)._samples)
        {
            if (s.Pointer() != sample) continue;
            s.InUse = false;
            break;
        }
        return HResult.S_OK;
    }
}

/// <summary>IBaseFilter。自前のピンの持ち主として、ピンの PIN_INFO から返すだけの、最小限のフィルター。</summary>
internal sealed unsafe class DxHostFilter : HostComObject
{
    static readonly nint s_vtable = BuildVtable(
        (nint)(delegate* unmanaged[Stdcall]<nint, Guid*, int>)&GetClassID,
        (nint)(delegate* unmanaged[Stdcall]<nint, int>)&Stop,
        (nint)(delegate* unmanaged[Stdcall]<nint, int>)&Pause,
        (nint)(delegate* unmanaged[Stdcall]<nint, long, int>)&Run,
        (nint)(delegate* unmanaged[Stdcall]<nint, uint, FilterState*, int>)&GetState,
        (nint)(delegate* unmanaged[Stdcall]<nint, nint, int>)&SetSyncSource,
        (nint)(delegate* unmanaged[Stdcall]<nint, nint*, int>)&GetSyncSource,
        (nint)(delegate* unmanaged[Stdcall]<nint, nint*, int>)&EnumPins,
        (nint)(delegate* unmanaged[Stdcall]<nint, char*, nint*, int>)&FindPin,
        (nint)(delegate* unmanaged[Stdcall]<nint, FilterInfo*, int>)&QueryFilterInfo,
        (nint)(delegate* unmanaged[Stdcall]<nint, nint, char*, int>)&JoinFilterGraph,
        (nint)(delegate* unmanaged[Stdcall]<nint, char**, int>)&QueryVendorInfo);

    internal volatile FilterState State;

    public DxHostFilter() : base((DxGuids.IID_IBaseFilter, s_vtable), (DxGuids.IID_IMediaFilter, s_vtable), (DxGuids.IID_IPersist, s_vtable))
    {
    }

    static DxHostFilter F(nint self) => Self<DxHostFilter>(self);

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int GetClassID(nint self, Guid* clsid)
    {
        if (clsid == null) return HResult.E_POINTER;
        *clsid = Guid.Empty;
        return HResult.S_OK;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int Stop(nint self)
    {
        F(self).State = FilterState.Stopped;
        return HResult.S_OK;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int Pause(nint self)
    {
        F(self).State = FilterState.Paused;
        return HResult.S_OK;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int Run(nint self, long start)
    {
        F(self).State = FilterState.Running;
        return HResult.S_OK;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int GetState(nint self, uint timeout, FilterState* state)
    {
        if (state == null) return HResult.E_POINTER;
        *state = F(self).State;
        return HResult.S_OK;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int SetSyncSource(nint self, nint clock) => HResult.S_OK;

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int GetSyncSource(nint self, nint* clock)
    {
        if (clock == null) return HResult.E_POINTER;
        *clock = 0;
        return HResult.S_OK;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int EnumPins(nint self, nint* e)
    {
        if (e != null) *e = 0;
        return HResult.E_NOTIMPL;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int FindPin(nint self, char* id, nint* pin)
    {
        if (pin != null) *pin = 0;
        return HResult.E_NOTIMPL;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int QueryFilterInfo(nint self, FilterInfo* info)
    {
        if (info == null) return HResult.E_POINTER;
        var name = "Tumiki";
        for (var i = 0; i < name.Length; i++) info->Name[i] = name[i];
        info->Name[name.Length] = '\0';
        info->Graph = 0;
        return HResult.S_OK;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int JoinFilterGraph(nint self, nint graph, char* name) => HResult.S_OK;

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int QueryVendorInfo(nint self, char** info)
    {
        if (info != null) *info = null;
        return HResult.E_NOTIMPL;
    }
}

/// <summary>
/// IFilterGraph。プラグインの「グラフに入っている」ための、最小限のグラフ (DirectShow のフィルターグラフは使わない)。
/// プラグインによっては、入力ピンの接続の途中で、グラフがないと VFW_E_NOT_IN_GRAPH で断る (Synth1 DXi) ので、JoinFilterGraph で渡す。
/// つなぎ直し (Reconnect) は、頼まれたピンを覚えておき、ホストが接続の手順のあとで行う (本物のグラフも、頼まれたその場ではなく、あとで行う)。
/// Synth1 DXi は、出力ピンをつなぐときに、入力ピンのつなぎ直しを頼み、それをしないと動かない (Pause が VFW_E_NO_ALLOCATOR になる)。
/// </summary>
internal sealed unsafe class DxHostGraph : HostComObject
{
    readonly List<nint> _reconnects = [];

    /// <summary>つなぎ直しを頼まれたピン (参照つき) を取り出す。受け取った側が Release する。</summary>
    public List<nint> TakeReconnects()
    {
        lock (_reconnects)
        {
            var list = new List<nint>(_reconnects);
            _reconnects.Clear();
            return list;
        }
    }

    static readonly nint s_vtable = BuildVtable(
        (nint)(delegate* unmanaged[Stdcall]<nint, nint, char*, int>)&AddFilter,
        (nint)(delegate* unmanaged[Stdcall]<nint, nint, int>)&RemoveFilter,
        (nint)(delegate* unmanaged[Stdcall]<nint, nint*, int>)&EnumFilters,
        (nint)(delegate* unmanaged[Stdcall]<nint, char*, nint*, int>)&FindFilterByName,
        (nint)(delegate* unmanaged[Stdcall]<nint, nint, nint, AmMediaType*, int>)&ConnectDirect,
        (nint)(delegate* unmanaged[Stdcall]<nint, nint, int>)&Reconnect,
        (nint)(delegate* unmanaged[Stdcall]<nint, nint, int>)&Disconnect,
        (nint)(delegate* unmanaged[Stdcall]<nint, int>)&SetDefaultSyncSource);

    const int VFW_E_NOT_FOUND = unchecked((int)0x80040216);

    public DxHostGraph() : base((DxGuids.IID_IFilterGraph, s_vtable))
    {
    }

    protected override void DisposeCore()
    {
        foreach (var pin in TakeReconnects()) Com.Release(pin);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int AddFilter(nint self, nint filter, char* name) => HResult.S_OK;

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int RemoveFilter(nint self, nint filter) => HResult.S_OK;

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int EnumFilters(nint self, nint* e)
    {
        if (e != null) *e = 0;
        return HResult.E_NOTIMPL;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int FindFilterByName(nint self, char* name, nint* filter)
    {
        if (filter != null) *filter = 0;
        return VFW_E_NOT_FOUND;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int ConnectDirect(nint self, nint output, nint input, AmMediaType* mt) =>
        output == 0 || input == 0 ? HResult.E_POINTER : PinCalls.Connect(output, input, mt);

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int Reconnect(nint self, nint pin)
    {
        if (pin == 0) return HResult.E_POINTER;
        var g = Self<DxHostGraph>(self);
        lock (g._reconnects)
        {
            if (g._reconnects.Contains(pin)) return HResult.S_OK;
            Com.AddRef(pin);
            g._reconnects.Add(pin);
        }
        return HResult.S_OK;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int Disconnect(nint self, nint pin) => pin == 0 ? HResult.E_POINTER : PinCalls.Disconnect(pin);

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int SetDefaultSyncSource(nint self) => HResult.S_OK;
}

/// <summary>自前のピンの共通部分 (IPin)。</summary>
internal abstract unsafe class DxHostPin : HostComObject
{
    protected static readonly nint[] PinMethods =
    [
        (nint)(delegate* unmanaged[Stdcall]<nint, nint, AmMediaType*, int>)&Connect,
        (nint)(delegate* unmanaged[Stdcall]<nint, nint, AmMediaType*, int>)&ReceiveConnection,
        (nint)(delegate* unmanaged[Stdcall]<nint, int>)&Disconnect,
        (nint)(delegate* unmanaged[Stdcall]<nint, nint*, int>)&ConnectedTo,
        (nint)(delegate* unmanaged[Stdcall]<nint, AmMediaType*, int>)&ConnectionMediaType,
        (nint)(delegate* unmanaged[Stdcall]<nint, PinInfo*, int>)&QueryPinInfo,
        (nint)(delegate* unmanaged[Stdcall]<nint, PinDirection*, int>)&QueryDirection,
        (nint)(delegate* unmanaged[Stdcall]<nint, char**, int>)&QueryId,
        (nint)(delegate* unmanaged[Stdcall]<nint, AmMediaType*, int>)&QueryAccept,
        (nint)(delegate* unmanaged[Stdcall]<nint, nint*, int>)&EnumMediaTypes,
        (nint)(delegate* unmanaged[Stdcall]<nint, nint*, uint*, int>)&QueryInternalConnections,
        (nint)(delegate* unmanaged[Stdcall]<nint, int>)&EndOfStream,
        (nint)(delegate* unmanaged[Stdcall]<nint, int>)&BeginFlush,
        (nint)(delegate* unmanaged[Stdcall]<nint, int>)&EndFlush,
        (nint)(delegate* unmanaged[Stdcall]<nint, long, long, double, int>)&NewSegment,
    ];

    readonly DxHostFilter _filter;
    readonly string _name;
    readonly PinDirection _direction;
    nint _connected;
    AmMediaType _mediaType;

    protected DxHostPin(DxHostFilter filter, string name, PinDirection direction, params (Guid Iid, nint Vtable)[] interfaces) : base(interfaces)
    {
        _filter = filter;
        _name = name;
        _direction = direction;
    }

    /// <summary>つながっている相手のピン (参照は持っている)。</summary>
    public nint Connected => _connected;

    /// <summary>つながっているときのチャンネル数。</summary>
    public int Channels { get; private set; }

    /// <summary>相手を覚える (送り側のピンが、プラグインの ReceiveConnection に成功したあとで呼ぶ)。</summary>
    public void SetConnection(nint pin, in AmMediaType mt)
    {
        ClearConnection();
        _connected = pin;
        Com.AddRef(pin);
        fixed (AmMediaType* p = &_mediaType) DxMediaTypes.Copy(p, mt);
        fixed (AmMediaType* p = &_mediaType) Channels = DxMediaTypes.IsFloatAudio(p, out var ch, out _) ? ch : 0;
    }

    public void ClearConnection()
    {
        Com.Clear(ref _connected);
        DxMediaTypes.Free(ref _mediaType);
        Channels = 0;
    }

    protected override void DisposeCore() => ClearConnection();

    /// <summary>受け側のピンが、相手からの接続を受けるか。</summary>
    protected virtual int OnReceiveConnection(nint connector, AmMediaType* mt) => HResult.E_UNEXPECTED;

    protected virtual int OnEndOfStream() => HResult.S_OK;

    static DxHostPin P(nint self) => Self<DxHostPin>(self);

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int Connect(nint self, nint receivePin, AmMediaType* mt) => HResult.E_NOTIMPL;

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int ReceiveConnection(nint self, nint connector, AmMediaType* mt)
    {
        try
        {
            return P(self).OnReceiveConnection(connector, mt);
        }
        catch
        {
            return HResult.E_FAIL;
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int Disconnect(nint self)
    {
        var p = P(self);
        if (p._connected == 0) return HResult.S_FALSE;
        p.ClearConnection();
        return HResult.S_OK;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int ConnectedTo(nint self, nint* pin)
    {
        if (pin == null) return HResult.E_POINTER;
        var p = P(self);
        *pin = p._connected;
        if (p._connected == 0) return HResult.VFW_E_NOT_CONNECTED;
        Com.AddRef(p._connected);
        return HResult.S_OK;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int ConnectionMediaType(nint self, AmMediaType* mt)
    {
        if (mt == null) return HResult.E_POINTER;
        var p = P(self);
        if (p._connected == 0)
        {
            *mt = default;
            return HResult.VFW_E_NOT_CONNECTED;
        }
        DxMediaTypes.Copy(mt, p._mediaType);
        return HResult.S_OK;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int QueryPinInfo(nint self, PinInfo* info)
    {
        if (info == null) return HResult.E_POINTER;
        var p = P(self);
        info->Filter = p._filter.AddRefPointer();
        info->Direction = p._direction;
        var n = Math.Min(p._name.Length, 127);
        for (var i = 0; i < n; i++) info->Name[i] = p._name[i];
        info->Name[n] = '\0';
        return HResult.S_OK;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int QueryDirection(nint self, PinDirection* direction)
    {
        if (direction == null) return HResult.E_POINTER;
        *direction = P(self)._direction;
        return HResult.S_OK;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int QueryId(nint self, char** id)
    {
        if (id == null) return HResult.E_POINTER;
        var name = P(self)._name;
        var p = (char*)Native.CoTaskMemAlloc((nuint)((name.Length + 1) * sizeof(char)));
        for (var i = 0; i < name.Length; i++) p[i] = name[i];
        p[name.Length] = '\0';
        *id = p;
        return HResult.S_OK;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int QueryAccept(nint self, AmMediaType* mt) =>
        DxMediaTypes.IsFloatAudio(mt, out _, out _) ? HResult.S_OK : HResult.S_FALSE;

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int EnumMediaTypes(nint self, nint* e)
    {
        // つなぐときは、ホストが完全なメディアタイプを渡すので、相手が列挙を求めることはない
        if (e != null) *e = 0;
        return HResult.E_NOTIMPL;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int QueryInternalConnections(nint self, nint* pins, uint* count) => HResult.E_NOTIMPL;

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int EndOfStream(nint self) => P(self).OnEndOfStream();

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int BeginFlush(nint self) => HResult.S_OK;

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int EndFlush(nint self) => HResult.S_OK;

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int NewSegment(nint self, long start, long stop, double rate) => HResult.S_OK;
}

/// <summary>送り側のピン (出力)。プラグインの入力ピンへつなぐ。</summary>
internal sealed unsafe class DxSourcePin : DxHostPin
{
    static readonly nint s_vtable = BuildVtable(PinMethods);

    public DxSourcePin(DxHostFilter filter) : base(filter, "Out", PinDirection.Output, (DxGuids.IID_IPin, s_vtable))
    {
    }
}

/// <summary>
/// 受け側のピン (入力 + IMemInputPin)。プラグインの出力ピンからつながれ、届いたサンプルを、
/// 前もって <see cref="BeginBlock"/> で教わった平面のバッファへ分けて書く。
/// </summary>
internal sealed unsafe class DxRenderPin : DxHostPin
{
    static readonly nint s_pinVtable = BuildVtable(PinMethods);

    static readonly nint s_memVtable = BuildVtable(
        (nint)(delegate* unmanaged[Stdcall]<nint, nint*, int>)&GetAllocator,
        (nint)(delegate* unmanaged[Stdcall]<nint, nint, int, int>)&NotifyAllocator,
        (nint)(delegate* unmanaged[Stdcall]<nint, AllocatorProperties*, int>)&GetAllocatorRequirements,
        (nint)(delegate* unmanaged[Stdcall]<nint, nint, int>)&Receive,
        (nint)(delegate* unmanaged[Stdcall]<nint, nint*, int, int*, int>)&ReceiveMultiple,
        (nint)(delegate* unmanaged[Stdcall]<nint, int>)&ReceiveCanBlock);

    readonly DxAllocator _allocator;
    readonly int _sampleRate;
    float** _targets;
    int _targetChannels;
    int _frames;
    int _written;

    public DxRenderPin(DxHostFilter filter, DxAllocator allocator, string name, int sampleRate)
        : base(filter, name, PinDirection.Input, (DxGuids.IID_IPin, s_pinVtable), (DxGuids.IID_IMemInputPin, s_memVtable))
    {
        _allocator = allocator;
        _sampleRate = sampleRate;
    }

    /// <summary>このブロックで、受け取ったサンプルを書く先 (チャンネルごとの平面のバッファ)。</summary>
    public void BeginBlock(float** targets, int channels, int frames)
    {
        _targets = targets;
        _targetChannels = channels;
        _frames = frames;
        _written = 0;
    }

    /// <summary>このブロックで受け取ったフレーム数。足りない分は、呼び出し側で 0 にする。</summary>
    public int Written => _written;

    protected override int OnReceiveConnection(nint connector, AmMediaType* mt)
    {
        if (Connected != 0) return HResult.VFW_E_ALREADY_CONNECTED;
        if (!DxMediaTypes.IsFloatAudio(mt, out _, out var rate) || rate != _sampleRate) return HResult.VFW_E_TYPE_NOT_ACCEPTED;
        SetConnection(connector, *mt);
        return HResult.S_OK;
    }

    void Write(nint sample)
    {
        var data = (float*)MediaSampleCalls.GetPointer(sample);
        var bytes = MediaSampleCalls.GetActualDataLength(sample);
        var channels = Channels;
        if (data == null || bytes <= 0 || channels <= 0 || _targets == null) return;
        var frames = Math.Min(bytes / (channels * sizeof(float)), _frames - _written);
        if (frames <= 0) return;
        for (var c = 0; c < _targetChannels; c++)
        {
            var dst = _targets[c];
            if (dst == null) continue;
            // モノラルの出力は、両方のチャンネルへ同じ音を書く
            var src = Math.Min(c, channels - 1);
            for (var i = 0; i < frames; i++) dst[_written + i] = data[i * channels + src];
        }
        _written += frames;
    }

    static DxRenderPin R(nint self) => Self<DxRenderPin>(self);

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int GetAllocator(nint self, nint* allocator)
    {
        if (allocator == null) return HResult.E_POINTER;
        *allocator = R(self)._allocator.AddRefPointer();
        return HResult.S_OK;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int NotifyAllocator(nint self, nint allocator, int readOnly) => HResult.S_OK;

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int GetAllocatorRequirements(nint self, AllocatorProperties* props) => HResult.E_NOTIMPL;

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int Receive(nint self, nint sample)
    {
        if (sample == 0) return HResult.E_POINTER;
        try
        {
            R(self).Write(sample);
            return HResult.S_OK;
        }
        catch
        {
            return HResult.E_FAIL;
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int ReceiveMultiple(nint self, nint* samples, int count, int* processed)
    {
        if (samples == null || processed == null) return HResult.E_POINTER;
        var r = R(self);
        for (var i = 0; i < count; i++) r.Write(samples[i]);
        *processed = count;
        return HResult.S_OK;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int ReceiveCanBlock(nint self) => HResult.S_FALSE;
}
