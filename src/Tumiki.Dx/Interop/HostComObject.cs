// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Tumiki.Dx.Interop;

/// <summary>
/// ホスト側で実装する COM のオブジェクト (ピン、アロケーター、サンプル、MFX のホストサイトなど) の土台。
/// インターフェイスごとに小さなネイティブのブロック { vtable, GCHandle } を持ち、プラグインにはそのアドレスを渡す。
/// vtable の関数は [UnmanagedCallersOnly] の静的なメソッドで、ブロックの GCHandle から管理側のオブジェクトを引く
/// (確保を起こさないので、オーディオスレッドから呼ばれてもよい)。
/// <para>
/// 寿命は参照の数ではなく、持ち主 (DxPlugin) が決める。プラグインを手放したあとで <see cref="Dispose"/> し、そこでブロックを解放する
/// (参照の数は、AddRef / Release の戻り値のために数えるだけ)。
/// </para>
/// </summary>
internal abstract unsafe class HostComObject : IDisposable
{
    readonly nint[] _blocks;
    readonly Guid[] _iids;
    GCHandle _handle;
    int _refs = 1;

    /// <param name="interfaces">持つインターフェイスと、その vtable。先頭のものを IUnknown としても返す。</param>
    protected HostComObject(params (Guid Iid, nint Vtable)[] interfaces)
    {
        _handle = GCHandle.Alloc(this);
        _blocks = new nint[interfaces.Length];
        _iids = new Guid[interfaces.Length];
        for (var i = 0; i < interfaces.Length; i++)
        {
            var block = (nint*)NativeMemory.AllocZeroed((nuint)(2 * sizeof(nint)));
            block[0] = interfaces[i].Vtable;
            block[1] = GCHandle.ToIntPtr(_handle);
            _blocks[i] = (nint)block;
            _iids[i] = interfaces[i].Iid;
        }
    }

    /// <summary>index 番目のインターフェイスのポインター (参照は増やさない)。</summary>
    public nint Pointer(int index = 0) => _blocks[index];

    /// <summary>プラグインへ渡すポインター (参照を 1 つ増やす。COM の「出力の引数は AddRef して返す」の決まり)。</summary>
    public nint AddRefPointer(int index = 0)
    {
        Interlocked.Increment(ref _refs);
        return _blocks[index];
    }

    public int RefCount => Volatile.Read(ref _refs);

    /// <summary>参照の数が 0 になったとき (サンプルが持ち主へ戻る、など)。</summary>
    protected virtual void OnFinalRelease()
    {
    }

    protected static T Self<T>(nint block) where T : HostComObject =>
        Unsafe.As<T>(GCHandle.FromIntPtr(((nint*)block)[1]).Target!);

    int QueryInterface(Guid* iid, nint* ppv)
    {
        if (ppv == null) return HResult.E_POINTER;
        *ppv = 0;
        if (*iid == DxGuids.IID_IUnknown)
        {
            *ppv = AddRefPointer(0);
            return HResult.S_OK;
        }
        for (var i = 0; i < _iids.Length; i++)
        {
            if (_iids[i] != *iid) continue;
            *ppv = AddRefPointer(i);
            return HResult.S_OK;
        }
        return HResult.E_NOINTERFACE;
    }

    uint AddRefCore() => (uint)Interlocked.Increment(ref _refs);

    uint ReleaseCore()
    {
        var n = Interlocked.Decrement(ref _refs);
        if (n == 0) OnFinalRelease();
        return (uint)Math.Max(0, n);
    }

    /// <summary>参照の数を 1 に戻す (使い回すサンプルを、もう一度渡す前に)。</summary>
    protected void ResetRefCount(int value = 1) => Volatile.Write(ref _refs, value);

    // ---- IUnknown (すべてのインターフェイスの先頭 3 つ) ----

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int QueryInterfaceEntry(nint self, Guid* iid, nint* ppv)
    {
        try
        {
            return Self<HostComObject>(self).QueryInterface(iid, ppv);
        }
        catch
        {
            return HResult.E_FAIL;
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static uint AddRefEntry(nint self) => Self<HostComObject>(self).AddRefCore();

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static uint ReleaseEntry(nint self)
    {
        try
        {
            return Self<HostComObject>(self).ReleaseCore();
        }
        catch
        {
            return 0;
        }
    }

    /// <summary>vtable を作る (IUnknown の 3 つの後ろに、methods を並べる)。プロセスの終わりまで解放しない。</summary>
    protected static nint BuildVtable(params nint[] methods)
    {
        var table = (nint*)NativeMemory.Alloc((nuint)((3 + methods.Length) * sizeof(nint)));
        table[0] = (nint)(delegate* unmanaged[Stdcall]<nint, Guid*, nint*, int>)&QueryInterfaceEntry;
        table[1] = (nint)(delegate* unmanaged[Stdcall]<nint, uint>)&AddRefEntry;
        table[2] = (nint)(delegate* unmanaged[Stdcall]<nint, uint>)&ReleaseEntry;
        for (var i = 0; i < methods.Length; i++) table[3 + i] = methods[i];
        return (nint)table;
    }

    public void Dispose()
    {
        DisposeCore();
        for (var i = 0; i < _blocks.Length; i++)
        {
            if (_blocks[i] == 0) continue;
            NativeMemory.Free((void*)_blocks[i]);
            _blocks[i] = 0;
        }
        if (_handle.IsAllocated) _handle.Free();
        GC.SuppressFinalize(this);
    }

    protected virtual void DisposeCore()
    {
    }
}
