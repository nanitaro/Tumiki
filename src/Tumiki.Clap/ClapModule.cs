// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Runtime.InteropServices;
using Tumiki.Clap.Interop;

namespace Tumiki.Clap;

/// <summary>.clap の中の 1 つのプラグインの説明 (clap_plugin_descriptor)。</summary>
public sealed record ClapDescriptorInfo(string Id, string Name, string Vendor, string Version, string Description, IReadOnlyList<string> Features)
{
    public bool HasFeature(string feature) => Features.Contains(feature, StringComparer.OrdinalIgnoreCase);

    public bool IsInstrument => HasFeature(ClapConstants.FeatureInstrument);

    public bool IsNoteEffect => HasFeature(ClapConstants.FeatureNoteEffect) || HasFeature(ClapConstants.FeatureNoteDetector);

    public bool IsAudioEffect => HasFeature(ClapConstants.FeatureAudioEffect) || HasFeature(ClapConstants.FeatureAnalyzer);
}

/// <summary>
/// 読み込んだ .clap (DLL) 1 つ。clap_entry の init は 1 つのファイルにつき 1 回だけ呼び、deinit は最後の利用者が手放したときに呼ぶ
/// (同じファイルのプラグインを複数作っても、init を重ねて呼ばない)。そのため、同じパスは同じものを使い回し、数を数える。
/// <see cref="Acquire"/> 1 回につき、<see cref="Dispose"/> を 1 回呼ぶこと。
/// </summary>
public sealed unsafe class ClapModule : IDisposable
{
    static readonly object s_lock = new();
    static readonly Dictionary<string, ClapModule> s_modules = new(StringComparer.OrdinalIgnoreCase);

    readonly nint _library;
    readonly ClapPluginEntry* _entry;
    int _references;

    public string Path { get; }

    internal ClapPluginFactory* Factory { get; }

    ClapModule(string path, nint library, ClapPluginEntry* entry, ClapPluginFactory* factory)
    {
        Path = path;
        _library = library;
        _entry = entry;
        Factory = factory;
    }

    /// <summary>.clap を読み込む (すでに読み込んでいれば、それを使い回す)。</summary>
    public static ClapModule Acquire(string path)
    {
        path = System.IO.Path.GetFullPath(path);
        lock (s_lock)
        {
            if (s_modules.TryGetValue(path, out var existing))
            {
                existing._references++;
                return existing;
            }

            var library = NativeLibrary.Load(path);
            try
            {
                if (!NativeLibrary.TryGetExport(library, "clap_entry", out var symbol) || symbol == 0)
                    throw new InvalidOperationException($"CLAP のエントリポイントがありません: {path}");
                var entry = (ClapPluginEntry*)symbol;
                if (!entry->ClapVersion.IsCompatible)
                    throw new NotSupportedException($"対応していない CLAP の版です ({entry->ClapVersion.Major}.{entry->ClapVersion.Minor}.{entry->ClapVersion.Revision})");

                var utf8Path = Utf8.Allocate(path);
                try
                {
                    if (entry->Init(utf8Path) == 0) throw new InvalidOperationException($"CLAP のモジュールを初期化できませんでした: {path}");
                }
                finally
                {
                    NativeMemory.Free(utf8Path);
                }

                ClapPluginFactory* factory;
                fixed (byte* id = Utf8.Terminated(ClapConstants.PluginFactoryId))
                    factory = (ClapPluginFactory*)entry->GetFactory(id);
                if (factory == null)
                {
                    entry->Deinit();
                    throw new InvalidOperationException($"CLAP のプラグインファクトリーがありません: {path}");
                }

                var module = new ClapModule(path, library, entry, factory) { _references = 1 };
                s_modules[path] = module;
                return module;
            }
            catch
            {
                NativeLibrary.Free(library);
                throw;
            }
        }
    }

    /// <summary>ID を指定して、ファクトリーを取る (clap_entry.get_factory。スレッドセーフ)。なければ null。</summary>
    public void* GetFactory(ReadOnlySpan<byte> id)
    {
        fixed (byte* p = Utf8.Terminated(id)) return _entry->GetFactory(p);
    }

    /// <summary>中のプラグインの説明の一覧。</summary>
    public IReadOnlyList<ClapDescriptorInfo> GetDescriptors()
    {
        var factory = Factory;
        var count = factory->GetPluginCount(factory);
        var list = new List<ClapDescriptorInfo>((int)Math.Min(count, 1024));
        for (uint i = 0; i < count && i < 1024; i++)
        {
            var desc = factory->GetPluginDescriptor(factory, i);
            if (desc != null && desc->ClapVersion.IsCompatible && desc->Id != null) list.Add(Describe(desc));
        }
        return list;
    }

    internal static ClapDescriptorInfo Describe(ClapPluginDescriptor* desc)
    {
        var features = new List<string>();
        if (desc->Features != null)
            for (var p = desc->Features; *p != null && features.Count < 256; p++) features.Add(Utf8.Read(*p));
        return new ClapDescriptorInfo(Utf8.Read(desc->Id), Utf8.Read(desc->Name), Utf8.Read(desc->Vendor), Utf8.Read(desc->Version), Utf8.Read(desc->Description), features);
    }

    /// <summary>手放す。最後の利用者なら、deinit を呼んで DLL を解放する。</summary>
    public void Dispose()
    {
        lock (s_lock)
        {
            if (_references <= 0) return;
            if (--_references > 0) return;
            s_modules.Remove(Path);
            try
            {
                _entry->Deinit();
            }
            finally
            {
                // deinit が失敗しても、DLL は手放す (残ると、プロセスの終わりまで読み込まれたままになる)
                NativeLibrary.Free(_library);
            }
        }
    }

    /// <summary>読み込んだままのモジュールの数 (テスト用)。</summary>
    internal static int LoadedCount
    {
        get
        {
            lock (s_lock) return s_modules.Count;
        }
    }
}

/// <summary>UTF-8 の、0 で終わる文字列の受け渡し。</summary>
internal static unsafe class Utf8
{
    public static string Read(byte* p) => p == null ? "" : Marshal.PtrToStringUTF8((nint)p) ?? "";

    /// <summary>固定長の文字配列 (name[256] など) を読む。</summary>
    public static string Read(byte* p, int capacity)
    {
        if (p == null) return "";
        var length = new ReadOnlySpan<byte>(p, capacity).IndexOf((byte)0);
        return System.Text.Encoding.UTF8.GetString(p, length < 0 ? capacity : length);
    }

    /// <summary>ネイティブのメモリに、0 で終わる UTF-8 を作る。NativeMemory.Free で解放する。</summary>
    public static byte* Allocate(string value)
    {
        var bytes = System.Text.Encoding.UTF8.GetBytes(value);
        var p = (byte*)NativeMemory.Alloc((nuint)bytes.Length + 1);
        bytes.AsSpan().CopyTo(new Span<byte>(p, bytes.Length));
        p[bytes.Length] = 0;
        return p;
    }

    /// <summary>0 で終わらない UTF-8 の ID に、0 を足した配列を作る。</summary>
    public static byte[] Terminated(ReadOnlySpan<byte> id)
    {
        var bytes = new byte[id.Length + 1];
        id.CopyTo(bytes);
        return bytes;
    }

    /// <summary>
    /// ファイルのパスを、Windows の ANSI のコードページ (日本語の環境なら Shift_JIS) の、0 で終わる文字列にする (Marshal.FreeHGlobal で解放する)。
    /// CLAP のパスは UTF-8 の決まりだが、受け取ったパスを ANSI として開くプラグインがある (Surge XT は、日本語を含むパスのプリセットを開けなかった)。
    /// UTF-8 で断られたときの試し直しに使う。ASCII だけのパス (UTF-8 と同じになる) と、ANSI で表せない文字を含むパスは null。
    /// </summary>
    public static byte* AllocateAnsiPath(string path)
    {
        if (path.All(c => c < 0x80)) return null;
        var p = Marshal.StringToHGlobalAnsi(path);
        if (Marshal.PtrToStringAnsi(p) == path) return (byte*)p;
        Marshal.FreeHGlobal(p);
        return null;
    }

    /// <summary>プラグインから受け取ったパスを読む。UTF-8 として正しくなければ、ANSI として読む (ANSI のパスを返してくるプラグインのため)。</summary>
    public static string ReadPath(byte* p)
    {
        if (p == null) return "";
        var bytes = MemoryMarshal.CreateReadOnlySpanFromNullTerminated(p);
        return System.Text.Unicode.Utf8.IsValid(bytes) ? System.Text.Encoding.UTF8.GetString(bytes) : Marshal.PtrToStringAnsi((nint)p) ?? "";
    }

    /// <summary>受け取った 0 で終わる文字列が、id (0 を含まない) と同じか。メモリを確保しない。</summary>
    public static bool Equals(byte* p, ReadOnlySpan<byte> id) =>
        p != null && MemoryMarshal.CreateReadOnlySpanFromNullTerminated(p).SequenceEqual(id);
}
