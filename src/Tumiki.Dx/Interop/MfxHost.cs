// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Tumiki.Dx.Interop;

/// <summary>
/// DXi へ渡すホストサイト (IMfxTempoMap、IMfxTimeConverter、IMfxMeterMap)。SDK の見本の CMfxHostSite と同じ組。
/// <para>
/// 時刻の決め方: tick は 960 PPQ (MFX_TIME の TF_TICKS の決まり)、テンポは 1 つだけで、ホストのトランスポートのテンポを使う。
/// 拍子は 4/4。曲の位置は扱わない (Tumiki のノードは、止めるまで連続するサンプル位置で動く)。
/// ライブの MIDI は OnInput で「ブロックの先頭からのずれ」を tick で渡し、DXi はそれを TF_SAMPLES へ直して置くので、
/// ずれの精度は 1 tick (120 BPM・48 kHz で 25 サンプル) になる。
/// </para>
/// </summary>
internal sealed unsafe class MfxHostSite : HostComObject
{
    public const int Ppq = 960;

    static readonly nint s_tempoVtable = BuildVtable(
        (nint)(delegate* unmanaged[Stdcall]<nint, int, int>)&TicksToMsecs,
        (nint)(delegate* unmanaged[Stdcall]<nint, int, int>)&MsecsToTicks,
        (nint)(delegate* unmanaged[Stdcall]<nint, int>)&GetTicksPerQuarterNote,
        (nint)(delegate* unmanaged[Stdcall]<nint, int, int>)&GetTempoIndexForTime,
        (nint)(delegate* unmanaged[Stdcall]<nint, int>)&GetTempoCount,
        (nint)(delegate* unmanaged[Stdcall]<nint, int, int*, int*, int>)&GetTempoAt);

    static readonly nint s_converterVtable = BuildVtable(
        (nint)(delegate* unmanaged[Stdcall]<nint, MfxTime*, MfxTimeFormat, int>)&ConvertMfxTime);

    static readonly nint s_meterVtable = BuildVtable(
        (nint)(delegate* unmanaged[Stdcall]<nint, int, int*, int*, int*, int>)&TicksToMbt,
        (nint)(delegate* unmanaged[Stdcall]<nint, int, int, int, int>)&MbtToTicks,
        (nint)(delegate* unmanaged[Stdcall]<nint, int, int>)&GetMeterIndexForTime,
        (nint)(delegate* unmanaged[Stdcall]<nint, int>)&GetMeterCount,
        (nint)(delegate* unmanaged[Stdcall]<nint, int, int*, int*, int*, int>)&GetMeterAt);

    double _tempo = 120;
    int _sampleRate = 48000;

    // 拍子 (分子 << 8 | EBeatValue) を 1 つの int に詰める。オーディオスレッドが更新し、DXi の別スレッドが読んでも、途中の値にならない
    int _timeSignature = (4 << 8) | 2;

    public MfxHostSite() : base(
        (DxGuids.IID_IMfxTempoMap, s_tempoVtable),
        (DxGuids.IID_IMfxTimeConverter, s_converterVtable),
        (DxGuids.IID_IMfxMeterMap, s_meterVtable))
    {
    }

    /// <summary>テンポ (BPM)。オーディオスレッドから、ブロックごとに更新してよい。</summary>
    public double Tempo
    {
        get => Volatile.Read(ref _tempo);
        set
        {
            if (double.IsFinite(value) && value > 0) Volatile.Write(ref _tempo, Math.Clamp(value, 1, 999));
        }
    }

    public int SampleRate
    {
        get => Volatile.Read(ref _sampleRate);
        set => Volatile.Write(ref _sampleRate, Math.Max(1, value));
    }

    /// <summary>
    /// 拍子 (分子 1〜32、分母は 1・2・4・8・16・32 のどれか。ほかの値は、近い値にする)。トランスポートの拍子を、ブロックごとに更新してよい。
    /// </summary>
    public void SetTimeSignature(int numerator, int denominator)
    {
        var beatValue = denominator switch { <= 1 => 0, <= 2 => 1, <= 4 => 2, <= 8 => 3, <= 16 => 4, _ => 5 };
        Volatile.Write(ref _timeSignature, (Math.Clamp(numerator, 1, 32) << 8) | beatValue);
    }

    public int TimeSigNumerator => Volatile.Read(ref _timeSignature) >> 8;

    public int TimeSigDenominator => 1 << (Volatile.Read(ref _timeSignature) & 0xFF);

    /// <summary>1 秒あたりの tick 数。</summary>
    public double TicksPerSecond => Tempo * Ppq / 60.0;

    /// <summary>サンプル数を tick にする (四捨五入)。</summary>
    public long SamplesToTicks(long samples) => (long)Math.Round(samples * TicksPerSecond / SampleRate);

    /// <summary>
    /// サンプル数を tick にする (切り上げ)。<see cref="TicksToSamples"/> で戻した値が、元のサンプル数以上になる。
    /// OnEvents で渡すイベントの時刻に使う: DXi は、処理済みサンプル数の時計の窓 [clock, clock + cSamp) に入ったイベントだけを有効にし、
    /// 窓より前の時刻のものは、有効にならないまま残るので、四捨五入で手前にずれてはいけない。
    /// </summary>
    public long SamplesToTicksCeiling(long samples) => (long)Math.Ceiling(samples * TicksPerSecond / SampleRate);

    public long TicksToSamples(long ticks) => (long)Math.Round(ticks * SampleRate / TicksPerSecond);

    /// <summary>MFX_TIME の形式を変える (秒・サンプル・tick・高分解能 tick・小節:拍:tick)。</summary>
    public int Convert(MfxTime* time, MfxTimeFormat format)
    {
        if (time == null) return HResult.E_POINTER;
        double seconds;
        switch (time->Format)
        {
            case MfxTimeFormat.Seconds: seconds = time->Seconds; break;
            case MfxTimeFormat.Samples: seconds = (double)time->Samples / SampleRate; break;
            case MfxTimeFormat.Ticks: seconds = time->Ticks / TicksPerSecond; break;
            case MfxTimeFormat.UTicks: seconds = time->UTicks / 65536.0 / TicksPerSecond; break;
            case MfxTimeFormat.Mbt:
            {
                var p = (byte*)time + 8;
                var ticks = MbtToTicksCore(*(int*)p, *(short*)(p + 4), *(short*)(p + 6));
                seconds = ticks / TicksPerSecond;
                break;
            }
            default: return HResult.E_INVALIDARG;
        }

        switch (format)
        {
            case MfxTimeFormat.Seconds: time->Seconds = seconds; break;
            case MfxTimeFormat.Samples: time->Samples = (long)Math.Round(seconds * SampleRate); break;
            case MfxTimeFormat.Ticks: time->Samples = 0; time->Ticks = (int)Math.Clamp(Math.Round(seconds * TicksPerSecond), int.MinValue, int.MaxValue); break;
            case MfxTimeFormat.UTicks: time->UTicks = (long)Math.Round(seconds * TicksPerSecond * 65536.0); break;
            case MfxTimeFormat.Mbt:
            {
                var ticks = (int)Math.Clamp(Math.Round(seconds * TicksPerSecond), 0, int.MaxValue);
                TicksToMbtCore(ticks, out var measure, out var beat, out var tick);
                time->Samples = 0;
                var p = (byte*)time + 8;
                *(int*)p = measure;
                *(short*)(p + 4) = (short)beat;
                *(short*)(p + 6) = (short)tick;
                break;
            }
            default: return HResult.E_INVALIDARG;
        }
        time->Format = format;
        return HResult.S_OK;
    }

    // 拍子は、トランスポートの拍子 (1 つだけ。曲の位置は伝えないので、小節は、エンジンを動かしてからの数え方)。
    // 小節と拍は 1 から数える (Cakewalk の表示と同じ)。1 拍 = 960 × 4 / 分母 tick、1 小節 = 1 拍 × 分子
    void TicksToMbtCore(int ticks, out int measure, out int beat, out int tick)
    {
        var (numerator, _, beatTicks) = TimeSignature();
        var beats = Math.Max(0, ticks) / beatTicks;
        measure = beats / numerator + 1;
        beat = beats % numerator + 1;
        tick = Math.Max(0, ticks) % beatTicks;
    }

    int MbtToTicksCore(int measure, int beat, int tick)
    {
        var (numerator, _, beatTicks) = TimeSignature();
        return ((Math.Max(1, measure) - 1) * numerator + Math.Max(1, beat) - 1) * beatTicks + tick;
    }

    /// <summary>分子と、EBeatValue (分母 1 → 0、2 → 1、4 → 2、8 → 3、16 → 4、32 → 5)、1 拍の tick の数。</summary>
    (int Numerator, int BeatValue, int BeatTicks) TimeSignature()
    {
        var packed = Volatile.Read(ref _timeSignature);
        var numerator = packed >> 8;
        var beatValue = packed & 0xFF;
        return (numerator, beatValue, Ppq * 4 >> beatValue);
    }

    static MfxHostSite H(nint self) => Self<MfxHostSite>(self);

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int TicksToMsecs(nint self, int ticks) => (int)Math.Round(ticks * 1000.0 / H(self).TicksPerSecond);

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int MsecsToTicks(nint self, int msecs) => (int)Math.Round(msecs * H(self).TicksPerSecond / 1000.0);

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int GetTicksPerQuarterNote(nint self) => Ppq;

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int GetTempoIndexForTime(nint self, int ticks) => 0;

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int GetTempoCount(nint self) => 1;

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int GetTempoAt(nint self, int index, int* ticks, int* bpm100)
    {
        if (index != 0) return HResult.E_INVALIDARG;
        if (ticks != null) *ticks = 0;
        if (bpm100 != null) *bpm100 = (int)Math.Round(H(self).Tempo * 100);
        return HResult.S_OK;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int ConvertMfxTime(nint self, MfxTime* time, MfxTimeFormat format) => H(self).Convert(time, format);

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int TicksToMbt(nint self, int ticks, int* measure, int* beat, int* tick)
    {
        H(self).TicksToMbtCore(ticks, out var m, out var b, out var t);
        if (measure != null) *measure = m;
        if (beat != null) *beat = b;
        if (tick != null) *tick = t;
        return HResult.S_OK;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int MbtToTicks(nint self, int measure, int beat, int tick) => H(self).MbtToTicksCore(measure, beat, tick);

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int GetMeterIndexForTime(nint self, int ticks) => 0;

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int GetMeterCount(nint self) => 1;

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int GetMeterAt(nint self, int index, int* measure, int* top, int* bottom)
    {
        if (index != 0) return HResult.E_INVALIDARG;
        var (numerator, beatValue, _) = H(self).TimeSignature();
        if (measure != null) *measure = 1;
        if (top != null) *top = numerator;
        if (bottom != null) *bottom = beatValue; // EBeatValue (分母 = 1 << beatValue)
        return HResult.S_OK;
    }
}

/// <summary>IMfxDataQueue。ライブの MIDI (3 バイトまで) を、作るときに確保した固定長の配列に貯めて、OnInput で DXi に渡す。</summary>
internal sealed unsafe class MfxDataQueue : HostComObject
{
    static readonly nint s_vtable = BuildVtable(
        (nint)(delegate* unmanaged[Stdcall]<nint, MfxData*, int>)&Add,
        (nint)(delegate* unmanaged[Stdcall]<nint, int*, int>)&GetCount,
        (nint)(delegate* unmanaged[Stdcall]<nint, int, MfxData*, int>)&GetAt);

    public const int Capacity = 2048;

    readonly MfxData* _items;
    int _count;

    public MfxDataQueue() : base((DxGuids.IID_IMfxDataQueue, s_vtable))
    {
        _items = (MfxData*)NativeMemory.AllocZeroed((nuint)(Capacity * sizeof(MfxData)));
    }

    public int Count => _count;

    /// <summary>1 つ足す。いっぱいなら false (捨てる)。</summary>
    public bool Push(int ticks, uint data)
    {
        if (_count >= Capacity) return false;
        _items[_count++] = new MfxData { Time = ticks, Data = data };
        return true;
    }

    public void Clear() => _count = 0;

    protected override void DisposeCore() => NativeMemory.Free(_items);

    static MfxDataQueue Q(nint self) => Self<MfxDataQueue>(self);

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int Add(nint self, MfxData* data)
    {
        if (data == null) return HResult.E_POINTER;
        return Q(self).Push(data->Time, data->Data) ? HResult.S_OK : HResult.E_OUTOFMEMORY;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int GetCount(nint self, int* count)
    {
        if (count == null) return HResult.E_POINTER;
        *count = Q(self)._count;
        return HResult.S_OK;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int GetAt(nint self, int index, MfxData* data)
    {
        var q = Q(self);
        if (data == null) return HResult.E_POINTER;
        if (index < 0 || index >= q._count) return HResult.E_INVALIDARG;
        *data = q._items[index];
        return HResult.S_OK;
    }
}

/// <summary>
/// IMfxBufferFactory。SysEx などの可変長のデータ (MFX_HBUFFER) を、DXi へ渡す。バッファは OnEvents の呼び出しの間だけ有効なので、
/// 作るときに確保した固定の領域から貸し、呼び出しごとに <see cref="Reset"/> で全部返す (オーディオスレッドで確保しない)。
/// ハンドルは、領域の中の { 印, 長さ, 本体 } の先頭のアドレス。本体は F0 から F7 までを含む (SDK の見本のホストと同じ)。
/// </summary>
internal sealed unsafe class MfxBufferFactory : HostComObject
{
    static readonly nint s_vtable = BuildVtable(
        (nint)(delegate* unmanaged[Stdcall]<nint, uint, nint*, int>)&Create,
        (nint)(delegate* unmanaged[Stdcall]<nint, nint, uint, nint*, int>)&CreateCopy,
        (nint)(delegate* unmanaged[Stdcall]<nint, nint, void**, uint*, int>)&GetPointer);

    /// <summary>領域の大きさ (バイト)。MidiBuffer の SysEx は 1 ブロック 8 KB・64 件までなので、ヘッダーを含めても余裕がある。</summary>
    public const int Capacity = 16 * 1024;

    const uint Tag = 0x4278664D; // 'MfxB'
    const int HeaderSize = 8;

    readonly byte* _arena;
    int _used;

    public MfxBufferFactory() : base((DxGuids.IID_IMfxBufferFactory, s_vtable))
    {
        _arena = (byte*)NativeMemory.AllocZeroed(Capacity);
    }

    /// <summary>貸したバッファを全部返す (OnEvents の呼び出しのあと、次の呼び出しの前に)。</summary>
    public void Reset() => _used = 0;

    /// <summary>data を写したバッファを貸す。領域が足りなければ false。</summary>
    public bool TryAdd(ReadOnlySpan<byte> data, out nint handle)
    {
        handle = 0;
        if (!TryAllocate((uint)data.Length, out var header)) return false;
        data.CopyTo(new Span<byte>(header + HeaderSize, data.Length));
        handle = (nint)header;
        return true;
    }

    /// <summary>本体は 8 バイトに揃える (ヘッダーの長さは 8 バイト)。</summary>
    bool TryAllocate(uint length, out byte* header)
    {
        header = null;
        var size = (int)((HeaderSize + (long)length + 7) & ~7L);
        if (length > Capacity || _used + size > Capacity) return false;
        header = _arena + _used;
        _used += size;
        *(uint*)header = Tag;
        *(uint*)(header + 4) = length;
        return true;
    }

    /// <summary>ハンドルが、この領域の中の、印のあるバッファか。</summary>
    bool TryGet(nint handle, out byte* header)
    {
        header = (byte*)handle;
        var offset = (long)header - (long)_arena;
        if (offset < 0 || offset + HeaderSize > _used || *(uint*)header != Tag)
        {
            header = null;
            return false;
        }
        return true;
    }

    protected override void DisposeCore() => NativeMemory.Free(_arena);

    static MfxBufferFactory F(nint self) => Self<MfxBufferFactory>(self);

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int Create(nint self, uint length, nint* handle)
    {
        if (handle == null) return HResult.E_POINTER;
        *handle = 0;
        if (!F(self).TryAllocate(length, out var header)) return HResult.E_OUTOFMEMORY;
        *handle = (nint)header;
        return HResult.S_OK;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int CreateCopy(nint self, nint old, uint length, nint* handle)
    {
        if (handle == null) return HResult.E_POINTER;
        *handle = 0;
        var f = F(self);
        if (!f.TryGet(old, out var source)) return HResult.E_INVALIDARG;
        // 領域が動かないので、先に元の長さを控える (新しいバッファの確保は、領域の続きに取る)
        var sourceLength = *(uint*)(source + 4);
        if (!f.TryAllocate(length, out var header)) return HResult.E_OUTOFMEMORY;
        var count = Math.Min(sourceLength, length);
        Buffer.MemoryCopy(source + HeaderSize, header + HeaderSize, count, count);
        *handle = (nint)header;
        return HResult.S_OK;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int GetPointer(nint self, nint handle, void** data, uint* length)
    {
        if (data == null) return HResult.E_POINTER;
        if (!F(self).TryGet(handle, out var header)) return HResult.E_INVALIDARG;
        *data = header + HeaderSize;
        if (length != null) *length = *(uint*)(header + 4);
        return HResult.S_OK;
    }
}

/// <summary>
/// IMfxEventQueue2。SysEx のイベント (MfxEvent の種類 Sysx) を、固定長の領域に貯めて、OnEvents で DXi に渡す。
/// DXi への読み取り専用の列なので、Add は断る (SDK の見本のホストと同じ)。バッファの工場は、持ち主 (DxPlugin) が渡す。
/// </summary>
internal sealed unsafe class MfxEventQueue : HostComObject
{
    static readonly nint s_vtable = BuildVtable(
        (nint)(delegate* unmanaged[Stdcall]<nint, byte*, int>)&Add,
        (nint)(delegate* unmanaged[Stdcall]<nint, int*, int>)&GetCount,
        (nint)(delegate* unmanaged[Stdcall]<nint, int, byte*, int>)&GetAt,
        (nint)(delegate* unmanaged[Stdcall]<nint, nint*, int>)&GetBufferFactory);

    /// <summary>1 回の OnEvents に渡せる SysEx の数 (MidiBuffer の SysEx は 1 ブロック 64 件まで)。</summary>
    public const int Capacity = 64;

    readonly MfxBufferFactory _factory;
    readonly byte* _events;
    int _count;

    public MfxEventQueue(MfxBufferFactory factory) : base((DxGuids.IID_IMfxEventQueue2, s_vtable), (DxGuids.IID_IMfxEventQueue, s_vtable))
    {
        _factory = factory;
        _events = (byte*)NativeMemory.AllocZeroed((nuint)(Capacity * MfxEventLayout.Size));
    }

    public int Count => _count;

    public void Clear() => _count = 0;

    /// <summary>SysEx のイベントを足す (time は tick、handle は <see cref="MfxBufferFactory.TryAdd"/> のハンドル)。いっぱいなら false。</summary>
    public bool AddSysEx(int ticks, nint handle)
    {
        if (_count >= Capacity) return false;
        var e = _events + _count * MfxEventLayout.Size;
        new Span<byte>(e, MfxEventLayout.Size).Clear();
        *(int*)(e + MfxEventLayout.Time) = ticks;
        *(int*)(e + MfxEventLayout.Type) = MfxEventLayout.Sysx;
        *(nint*)(e + MfxEventLayout.Payload) = handle;
        _count++;
        return true;
    }

    protected override void DisposeCore() => NativeMemory.Free(_events);

    static MfxEventQueue Q(nint self) => Self<MfxEventQueue>(self);

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int Add(nint self, byte* mfxEvent) => HResult.E_FAIL;

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int GetCount(nint self, int* count)
    {
        if (count == null) return HResult.E_POINTER;
        *count = Q(self)._count;
        return HResult.S_OK;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int GetAt(nint self, int index, byte* mfxEvent)
    {
        var q = Q(self);
        if (mfxEvent == null) return HResult.E_POINTER;
        if (index < 0 || index >= q._count) return HResult.E_INVALIDARG;
        Buffer.MemoryCopy(q._events + index * MfxEventLayout.Size, mfxEvent, MfxEventLayout.Size, MfxEventLayout.Size);
        return HResult.S_OK;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int GetBufferFactory(nint self, nint* factory)
    {
        if (factory == null) return HResult.E_POINTER;
        *factory = Q(self)._factory.AddRefPointer();
        return HResult.S_OK;
    }
}

/// <summary>IPropertyPageSite。プロパティページが「値が変わった」と知らせてきたら、印を立てる (画面スレッドの Idle で Apply する)。</summary>
internal sealed unsafe class DxPropertyPageSite : HostComObject
{
    static readonly nint s_vtable = BuildVtable(
        (nint)(delegate* unmanaged[Stdcall]<nint, uint, int>)&OnStatusChange,
        (nint)(delegate* unmanaged[Stdcall]<nint, uint*, int>)&GetLocaleID,
        (nint)(delegate* unmanaged[Stdcall]<nint, nint*, int>)&GetPageContainer,
        (nint)(delegate* unmanaged[Stdcall]<nint, nint, int>)&TranslateAccelerator);

    public DxPropertyPageSite() : base((DxGuids.IID_IPropertyPageSite, s_vtable))
    {
    }

    /// <summary>ページが変わったと知らせてきた (PROPPAGESTATUS_DIRTY / VALIDATE)。</summary>
    public volatile bool Dirty;

    static DxPropertyPageSite S(nint self) => Self<DxPropertyPageSite>(self);

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int OnStatusChange(nint self, uint flags)
    {
        if ((flags & 3) != 0) S(self).Dirty = true;
        return HResult.S_OK;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int GetLocaleID(nint self, uint* lcid)
    {
        if (lcid == null) return HResult.E_POINTER;
        *lcid = 0x0400; // LOCALE_USER_DEFAULT
        return HResult.S_OK;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int GetPageContainer(nint self, nint* container)
    {
        if (container != null) *container = 0;
        return HResult.E_NOTIMPL;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int TranslateAccelerator(nint self, nint msg) => HResult.S_FALSE;
}
