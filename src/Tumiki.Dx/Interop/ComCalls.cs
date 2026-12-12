// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

namespace Tumiki.Dx.Interop;

// プラグイン側の COM のメソッドを、vtable の番号で直接呼ぶ。
// ComWrappers の RCW を使わないのは、(1) オーディオスレッドで確保を起こさないため、(2) アパートメントをまたぐ
// マーシャリングを起こさないため (プラグインは画面スレッドで作り、オーディオスレッドから生のポインターで呼ぶ。VST3 と同じ扱い)。
// 呼び出し規約は stdcall (x64 では無視され、x86 の COM の規約に合う)。

internal static unsafe class Com
{
    public static void* Method(nint p, int index) => (*(void***)p)[index];

    public static int QueryInterface(nint p, Guid iid, out nint ppv)
    {
        nint result = 0;
        var hr = ((delegate* unmanaged[Stdcall]<nint, Guid*, nint*, int>)Method(p, 0))(p, &iid, &result);
        ppv = hr >= 0 ? result : 0;
        return hr;
    }

    /// <summary>インターフェイスを問い合わせる。持っていなければ 0。</summary>
    public static nint Query(nint p, Guid iid) => p != 0 && QueryInterface(p, iid, out var q) >= 0 ? q : 0;

    public static uint AddRef(nint p) => ((delegate* unmanaged[Stdcall]<nint, uint>)Method(p, 1))(p);

    public static uint Release(nint p) => ((delegate* unmanaged[Stdcall]<nint, uint>)Method(p, 2))(p);

    /// <summary>参照を手放して 0 にする (0 なら何もしない)。</summary>
    public static void Clear(ref nint p)
    {
        if (p == 0) return;
        Release(p);
        p = 0;
    }
}

/// <summary>IBaseFilter (IPersist + IMediaFilter + IBaseFilter)。</summary>
internal static unsafe class BaseFilterCalls
{
    public static int GetClassID(nint f, out Guid clsid)
    {
        Guid g;
        var hr = ((delegate* unmanaged[Stdcall]<nint, Guid*, int>)Com.Method(f, 3))(f, &g);
        clsid = g;
        return hr;
    }

    public static int Stop(nint f) => ((delegate* unmanaged[Stdcall]<nint, int>)Com.Method(f, 4))(f);

    public static int Pause(nint f) => ((delegate* unmanaged[Stdcall]<nint, int>)Com.Method(f, 5))(f);

    public static int Run(nint f, long start) => ((delegate* unmanaged[Stdcall]<nint, long, int>)Com.Method(f, 6))(f, start);

    public static int GetState(nint f, uint timeoutMs, out FilterState state)
    {
        FilterState s;
        var hr = ((delegate* unmanaged[Stdcall]<nint, uint, FilterState*, int>)Com.Method(f, 7))(f, timeoutMs, &s);
        state = s;
        return hr;
    }

    public static int SetSyncSource(nint f, nint clock) => ((delegate* unmanaged[Stdcall]<nint, nint, int>)Com.Method(f, 8))(f, clock);

    public static int EnumPins(nint f, out nint e)
    {
        nint r;
        var hr = ((delegate* unmanaged[Stdcall]<nint, nint*, int>)Com.Method(f, 10))(f, &r);
        e = hr >= 0 ? r : 0;
        return hr;
    }

    public static int JoinFilterGraph(nint f, nint graph, char* name) =>
        ((delegate* unmanaged[Stdcall]<nint, nint, char*, int>)Com.Method(f, 13))(f, graph, name);
}

/// <summary>IEnumPins。</summary>
internal static unsafe class EnumPinsCalls
{
    /// <summary>次のピン (参照つき)。なければ 0。</summary>
    public static nint Next(nint e)
    {
        nint pin = 0;
        uint fetched = 0;
        var hr = ((delegate* unmanaged[Stdcall]<nint, uint, nint*, uint*, int>)Com.Method(e, 3))(e, 1, &pin, &fetched);
        return hr == HResult.S_OK && fetched == 1 ? pin : 0;
    }
}

/// <summary>IEnumMediaTypes。</summary>
internal static unsafe class EnumMediaTypesCalls
{
    /// <summary>次のメディアタイプ (CoTaskMemAlloc されたもの)。なければ 0。</summary>
    public static AmMediaType* Next(nint e)
    {
        AmMediaType* mt = null;
        uint fetched = 0;
        var hr = ((delegate* unmanaged[Stdcall]<nint, uint, AmMediaType**, uint*, int>)Com.Method(e, 3))(e, 1, &mt, &fetched);
        return hr == HResult.S_OK && fetched == 1 ? mt : null;
    }
}

/// <summary>IPin。</summary>
internal static unsafe class PinCalls
{
    public static int Connect(nint pin, nint receivePin, AmMediaType* mt) =>
        ((delegate* unmanaged[Stdcall]<nint, nint, AmMediaType*, int>)Com.Method(pin, 3))(pin, receivePin, mt);

    public static int ReceiveConnection(nint pin, nint connector, AmMediaType* mt) =>
        ((delegate* unmanaged[Stdcall]<nint, nint, AmMediaType*, int>)Com.Method(pin, 4))(pin, connector, mt);

    public static int Disconnect(nint pin) => ((delegate* unmanaged[Stdcall]<nint, int>)Com.Method(pin, 5))(pin);

    public static int QueryPinInfo(nint pin, PinInfo* info) =>
        ((delegate* unmanaged[Stdcall]<nint, PinInfo*, int>)Com.Method(pin, 8))(pin, info);

    public static int QueryDirection(nint pin, out PinDirection direction)
    {
        PinDirection d;
        var hr = ((delegate* unmanaged[Stdcall]<nint, PinDirection*, int>)Com.Method(pin, 9))(pin, &d);
        direction = d;
        return hr;
    }

    public static int EnumMediaTypes(nint pin, out nint e)
    {
        nint r;
        var hr = ((delegate* unmanaged[Stdcall]<nint, nint*, int>)Com.Method(pin, 12))(pin, &r);
        e = hr >= 0 ? r : 0;
        return hr;
    }

    public static int EndOfStream(nint pin) => ((delegate* unmanaged[Stdcall]<nint, int>)Com.Method(pin, 14))(pin);

    public static int NewSegment(nint pin, long start, long stop, double rate) =>
        ((delegate* unmanaged[Stdcall]<nint, long, long, double, int>)Com.Method(pin, 17))(pin, start, stop, rate);

    /// <summary>ピンの名前と、持ち主のフィルターの参照を手放した PIN_INFO。</summary>
    public static (string Name, PinDirection Direction) Info(nint pin)
    {
        PinInfo info;
        if (QueryPinInfo(pin, &info) < 0) return ("", PinDirection.Input);
        if (info.Filter != 0) Com.Release(info.Filter);
        return (new string(info.Name), info.Direction);
    }
}

/// <summary>IMemInputPin。</summary>
internal static unsafe class MemInputPinCalls
{
    public static int GetAllocatorRequirements(nint pin, AllocatorProperties* props) =>
        ((delegate* unmanaged[Stdcall]<nint, AllocatorProperties*, int>)Com.Method(pin, 5))(pin, props);

    public static int NotifyAllocator(nint pin, nint allocator, bool readOnly) =>
        ((delegate* unmanaged[Stdcall]<nint, nint, int, int>)Com.Method(pin, 4))(pin, allocator, readOnly ? 1 : 0);

    public static int Receive(nint pin, nint sample) =>
        ((delegate* unmanaged[Stdcall]<nint, nint, int>)Com.Method(pin, 6))(pin, sample);
}

/// <summary>IMediaSample (受け取った・渡されたサンプルを読む)。</summary>
internal static unsafe class MediaSampleCalls
{
    public static byte* GetPointer(nint s)
    {
        byte* p = null;
        return ((delegate* unmanaged[Stdcall]<nint, byte**, int>)Com.Method(s, 3))(s, &p) >= 0 ? p : null;
    }

    public static int GetActualDataLength(nint s) => ((delegate* unmanaged[Stdcall]<nint, int>)Com.Method(s, 11))(s);
}

/// <summary>IPersistStream (IPersist の GetClassID の後ろ)。</summary>
internal static unsafe class PersistStreamCalls
{
    public static int Load(nint p, nint stream) => ((delegate* unmanaged[Stdcall]<nint, nint, int>)Com.Method(p, 5))(p, stream);

    public static int Save(nint p, nint stream, bool clearDirty) =>
        ((delegate* unmanaged[Stdcall]<nint, nint, int, int>)Com.Method(p, 6))(p, stream, clearDirty ? 1 : 0);
}

/// <summary>IStream (使う分だけ。ISequentialStream の Read / Write の後ろ)。</summary>
internal static unsafe class StreamCalls
{
    public static int Write(nint s, void* data, uint size)
    {
        uint written;
        return ((delegate* unmanaged[Stdcall]<nint, void*, uint, uint*, int>)Com.Method(s, 4))(s, data, size, &written);
    }

    public static int Seek(nint s, long move, uint origin)
    {
        ulong pos;
        return ((delegate* unmanaged[Stdcall]<nint, long, uint, ulong*, int>)Com.Method(s, 5))(s, move, origin, &pos);
    }

    public static long Position(nint s)
    {
        ulong pos;
        return ((delegate* unmanaged[Stdcall]<nint, long, uint, ulong*, int>)Com.Method(s, 5))(s, 0, 1, &pos) >= 0 ? (long)pos : 0;
    }
}

/// <summary>IClassFactory。</summary>
internal static unsafe class ClassFactoryCalls
{
    public static int CreateInstance(nint factory, Guid iid, out nint obj)
    {
        nint r;
        var hr = ((delegate* unmanaged[Stdcall]<nint, nint, Guid*, nint*, int>)Com.Method(factory, 3))(factory, 0, &iid, &r);
        obj = hr >= 0 ? r : 0;
        return hr;
    }
}

/// <summary>IMfxSoftSynth (DXi)。</summary>
internal static unsafe class MfxSoftSynthCalls
{
    public static int Connect(nint s, nint context) => ((delegate* unmanaged[Stdcall]<nint, nint, int>)Com.Method(s, 3))(s, context);

    public static int Disconnect(nint s) => ((delegate* unmanaged[Stdcall]<nint, int>)Com.Method(s, 4))(s);

    public static int OnStart(nint s, int time) => ((delegate* unmanaged[Stdcall]<nint, int, int>)Com.Method(s, 5))(s, time);

    public static int OnStop(nint s, int time) => ((delegate* unmanaged[Stdcall]<nint, int, int>)Com.Method(s, 7))(s, time);

    /// <summary>
    /// OnEvents (OnLoop の次、vtable の 8 番)。曲の位置 (OnStart からの tick) つきのイベントを渡す。SysEx は、これでしか渡せない。
    /// MFX_CHANNEL は C の long (4 バイト)。
    /// </summary>
    public static int OnEvents(nint s, int timeFrom, int timeThru, int channel, nint queue) =>
        ((delegate* unmanaged[Stdcall]<nint, int, int, int, nint, int>)Com.Method(s, 8))(s, timeFrom, timeThru, channel, queue);

    public static int OnInput(nint s, int channel, nint queue) =>
        ((delegate* unmanaged[Stdcall]<nint, int, nint, int>)Com.Method(s, 9))(s, channel, queue);
}

/// <summary>IMediaParamInfo と IMediaParams (パラメータ)。</summary>
internal static unsafe class MediaParamCalls
{
    public static int GetParamCount(nint info, out uint count)
    {
        uint c;
        var hr = ((delegate* unmanaged[Stdcall]<nint, uint*, int>)Com.Method(info, 3))(info, &c);
        count = hr >= 0 ? c : 0;
        return hr;
    }

    public static int GetParamInfo(nint info, uint index, MpParamInfo* result) =>
        ((delegate* unmanaged[Stdcall]<nint, uint, MpParamInfo*, int>)Com.Method(info, 4))(info, index, result);

    /// <summary>GetParamText の文字列 (CoTaskMemAlloc されたもの。null 区切りの並び)。</summary>
    public static int GetParamText(nint info, uint index, out nint text)
    {
        nint t;
        var hr = ((delegate* unmanaged[Stdcall]<nint, uint, nint*, int>)Com.Method(info, 5))(info, index, &t);
        text = hr >= 0 ? t : 0;
        return hr;
    }

    public static int GetParam(nint p, uint index, out float value)
    {
        float v;
        var hr = ((delegate* unmanaged[Stdcall]<nint, uint, float*, int>)Com.Method(p, 3))(p, index, &v);
        value = v;
        return hr;
    }

    public static int SetParam(nint p, uint index, float value) =>
        ((delegate* unmanaged[Stdcall]<nint, uint, float, int>)Com.Method(p, 4))(p, index, value);
}

/// <summary>ISpecifyPropertyPages と IPropertyPage。</summary>
internal static unsafe class PropertyPageCalls
{
    public static int GetPages(nint specify, CaUuid* pages) =>
        ((delegate* unmanaged[Stdcall]<nint, CaUuid*, int>)Com.Method(specify, 3))(specify, pages);

    public static int SetPageSite(nint page, nint site) => ((delegate* unmanaged[Stdcall]<nint, nint, int>)Com.Method(page, 3))(page, site);

    public static int Activate(nint page, nint parent, NativeRect* rect, bool modal) =>
        ((delegate* unmanaged[Stdcall]<nint, nint, NativeRect*, int, int>)Com.Method(page, 4))(page, parent, rect, modal ? 1 : 0);

    public static int Deactivate(nint page) => ((delegate* unmanaged[Stdcall]<nint, int>)Com.Method(page, 5))(page);

    public static int GetPageInfo(nint page, PropPageInfo* info) =>
        ((delegate* unmanaged[Stdcall]<nint, PropPageInfo*, int>)Com.Method(page, 6))(page, info);

    public static int SetObjects(nint page, uint count, nint* objects) =>
        ((delegate* unmanaged[Stdcall]<nint, uint, nint*, int>)Com.Method(page, 7))(page, count, objects);

    public static int Show(nint page, uint cmdShow) => ((delegate* unmanaged[Stdcall]<nint, uint, int>)Com.Method(page, 8))(page, cmdShow);

    public static int Move(nint page, NativeRect* rect) => ((delegate* unmanaged[Stdcall]<nint, NativeRect*, int>)Com.Method(page, 9))(page, rect);

    public static int IsPageDirty(nint page) => ((delegate* unmanaged[Stdcall]<nint, int>)Com.Method(page, 10))(page);

    public static int Apply(nint page) => ((delegate* unmanaged[Stdcall]<nint, int>)Com.Method(page, 11))(page);
}
