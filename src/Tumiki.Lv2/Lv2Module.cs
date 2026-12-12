// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Runtime.InteropServices;
using Tumiki.Lv2.Interop;

namespace Tumiki.Lv2;

/// <summary>
/// 読み込んだ LV2 の DLL。プラグインの DLL と画面の DLL の両方に使う。
/// 同じ DLL を何度読み込んでも、Windows が数えるので、インスタンスごとに 1 つ持ってよい。
/// </summary>
internal sealed unsafe class Lv2Module : IDisposable
{
    const int MaxDescriptors = 65536;

    static int s_loaded;

    nint _library;
    Lv2LibDescriptor* _lib;

    Lv2Module(nint library) => _library = library;

    /// <summary>読み込んだままの数 (テスト用)。</summary>
    internal static int LoadedCount => Volatile.Read(ref s_loaded);

    public static Lv2Module Load(string path)
    {
        if (!File.Exists(path)) throw new FileNotFoundException($"プラグインの DLL が見つかりません: {path}", path);
        var module = new Lv2Module(NativeLibrary.Load(path));
        Interlocked.Increment(ref s_loaded);
        return module;
    }

    /// <summary>URI のプラグインを探す。新しい入口 (lv2_lib_descriptor) があれば、そちらを使う。</summary>
    public Lv2Descriptor* FindPlugin(string uri, byte* bundlePath, Lv2Feature** features)
    {
        if (NativeLibrary.TryGetExport(_library, "lv2_lib_descriptor", out var libEntry))
        {
            if (_lib == null) _lib = ((delegate* unmanaged[Cdecl]<byte*, Lv2Feature**, Lv2LibDescriptor*>)libEntry)(bundlePath, features);
            if (_lib != null)
                for (uint i = 0; i < MaxDescriptors && _lib->GetPlugin(_lib->Handle, i) is var d && d != null; i++)
                    if (NativeText.Read(d->Uri) == uri) return d;
        }
        if (NativeLibrary.TryGetExport(_library, "lv2_descriptor", out var entry))
        {
            for (uint i = 0; i < MaxDescriptors && ((delegate* unmanaged[Cdecl]<uint, Lv2Descriptor*>)entry)(i) is var d && d != null; i++)
                if (NativeText.Read(d->Uri) == uri) return d;
        }
        return null;
    }

    public Lv2UiDescriptor* FindUi(string uri)
    {
        if (!NativeLibrary.TryGetExport(_library, "lv2ui_descriptor", out var entry)) return null;
        for (uint i = 0; i < MaxDescriptors && ((delegate* unmanaged[Cdecl]<uint, Lv2UiDescriptor*>)entry)(i) is var d && d != null; i++)
            if (NativeText.Read(d->Uri) == uri) return d;
        return null;
    }

    public void Dispose()
    {
        if (_library == 0) return;
        try
        {
            if (_lib != null && _lib->Cleanup != null) _lib->Cleanup(_lib->Handle);
        }
        finally
        {
            _lib = null;
            NativeLibrary.Free(_library);
            _library = 0;
            Interlocked.Decrement(ref s_loaded);
        }
    }
}
