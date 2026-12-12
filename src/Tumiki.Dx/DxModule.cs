// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Runtime.InteropServices;
using Tumiki.Dx.Interop;

namespace Tumiki.Dx;

/// <summary>
/// DX / DXi の DLL から、COM のオブジェクトを作る。CoCreateInstance ではなく、DLL の DllGetClassObject を直接呼ぶ。
/// CoCreateInstance だと、呼んだスレッドのアパートメントと、プラグインの ThreadingModel が合わないとき (テストの MTA のスレッドなど)、
/// 別のアパートメントで作られてプロキシーが返る。プロキシー越しでは、自前のピン (マーシャリングできない) を渡せないため。
/// </summary>
internal static unsafe class DxModule
{
    static readonly object s_lock = new();
    static readonly Dictionary<string, nint> s_modules = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// CLSID のオブジェクトを作り、IUnknown を返す (参照つき)。path が空か読み込めないときは、登録を見る CoCreateInstance で作る。
    /// DLL は手放さない (MFC の DX プラグインには、外すと落ちるものがある。SDK の注意書きの 3 番)。
    /// </summary>
    public static nint Create(string path, Guid clsid, out string? error)
    {
        error = null;
        if (path.Length > 0 && File.Exists(path))
        {
            var module = Load(path);
            if (module != 0)
            {
                var getClassObject = (delegate* unmanaged[Stdcall]<Guid*, Guid*, nint*, int>)Native.GetProcAddress(module, "DllGetClassObject");
                if (getClassObject != null)
                {
                    nint factory;
                    var iid = DxGuids.IID_IClassFactory;
                    var hr = getClassObject(&clsid, &iid, &factory);
                    if (hr >= 0 && factory != 0)
                    {
                        hr = ClassFactoryCalls.CreateInstance(factory, DxGuids.IID_IUnknown, out var obj);
                        Com.Release(factory);
                        if (hr >= 0 && obj != 0) return obj;
                        error = $"オブジェクトを作れませんでした (0x{hr:X8})";
                        return 0;
                    }
                    if (hr != HResult.CLASS_E_CLASSNOTAVAILABLE)
                    {
                        error = $"DllGetClassObject が失敗しました (0x{hr:X8})";
                        return 0;
                    }
                }
            }
        }

        // DLL を直接使えないときは、登録から作る (呼んだスレッドのアパートメントによってはプロキシーになる)
        var unknown = DxGuids.IID_IUnknown;
        var created = Native.CoCreateInstance(&clsid, 0, Native.CLSCTX_INPROC_SERVER, &unknown, out var result);
        if (created >= 0 && result != 0) return result;
        error ??= $"プラグインを作れませんでした (0x{created:X8})";
        return 0;
    }

    static nint Load(string path)
    {
        lock (s_lock)
        {
            if (s_modules.TryGetValue(path, out var module)) return module;
            module = Native.LoadLibraryW(path);
            if (module != 0) s_modules[path] = module;
            return module;
        }
    }

    /// <summary>このスレッドで COM を使えるようにする (すでに初期化されていれば、そのまま)。</summary>
    public static void EnsureComInitialized()
    {
        // COINIT_APARTMENTTHREADED。すでに別のモデルで初期化されていれば RPC_E_CHANGED_MODE が返るが、そのまま使える
        _ = Native.CoInitializeEx(0, 2);
    }

    /// <summary>CoTaskMemAlloc された文字列を読んで解放する。</summary>
    public static string? TakeString(nint p)
    {
        if (p == 0) return null;
        var s = Marshal.PtrToStringUni(p);
        Native.CoTaskMemFree(p);
        return s;
    }
}
