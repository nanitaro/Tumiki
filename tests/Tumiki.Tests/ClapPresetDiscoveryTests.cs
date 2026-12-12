// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Tumiki.Clap;
using Tumiki.Clap.Interop;
using Tumiki.Plugins;

namespace Tumiki.Tests;

/// <summary>
/// CLAP の preset-discovery の一覧作り (<see cref="ClapPresetDiscovery"/>) と、ノードの「プログラム」への写し (<see cref="ClapPresetList"/>)。
/// 手元に preset-discovery を持つ CLAP がないので、偽のファクトリーとプロバイダーを C# で作る (プラグインと同じく、関数ポインタの表で渡す)。
/// 偽物の振る舞いは、静的な台本 (Script) で決める。台本と上限の値を共有するので、同時に動かさない。
/// </summary>
[Collection("ClapPresetDiscovery")]
public unsafe class ClapPresetDiscoveryTests : IDisposable
{
    const string PluginId = "com.example.synth";

    /// <summary>偽のプロバイダーが知らせるプリセット。</summary>
    sealed record FakePreset(string? Name, string? LoadKey, string[] ClapIds, ClapPresetFlags? Flags = null);

    sealed class Script
    {
        public List<string?> Filetypes { get; } = [];
        public List<(uint Kind, string? Path, ClapPresetFlags Flags)> Locations { get; } = [];
        public Func<uint, string?, IEnumerable<FakePreset>> Metadata { get; set; } = (_, _) => [];
        public bool InitResult { get; set; } = true;

        /// <summary>Surge XT と同じく、受け取ったパスを ANSI として開く (UTF-8 の日本語のパスは開けない) ふりをする。</summary>
        public bool OpensPathsAsAnsi { get; set; }

        // 偽物が記録すること
        public List<(uint Kind, string? Location)> MetadataCalls { get; } = [];
        public int Destroyed;
        public int StoppedByHost;
    }

    static Script s_script = new();
    static ClapPresetDiscoveryIndexer* s_indexer;
    static readonly List<nint> s_strings = [];

    readonly ClapPresetDiscoveryFactory* _factory;
    readonly ClapPresetDiscoveryProviderDescriptor* _descriptor;
    readonly ClapPresetDiscoveryProvider* _provider;
    readonly string _dir = Path.Combine(AppContext.BaseDirectory, "ClapPresetDiscoveryTests", Guid.NewGuid().ToString("N"));

    public ClapPresetDiscoveryTests()
    {
        s_script = new Script();
        _descriptor = (ClapPresetDiscoveryProviderDescriptor*)NativeMemory.AllocZeroed((nuint)sizeof(ClapPresetDiscoveryProviderDescriptor));
        _descriptor->ClapVersion = ClapVersion.Current;
        _descriptor->Id = Str("com.example.presets");
        _descriptor->Name = Str("Example presets");
        _provider = (ClapPresetDiscoveryProvider*)NativeMemory.AllocZeroed((nuint)sizeof(ClapPresetDiscoveryProvider));
        _provider->Desc = _descriptor;
        _provider->Init = &ProviderInit;
        _provider->Destroy = &ProviderDestroy;
        _provider->GetMetadata = &ProviderGetMetadata;
        _factory = (ClapPresetDiscoveryFactory*)NativeMemory.AllocZeroed((nuint)sizeof(ClapPresetDiscoveryFactory));
        _factory->Count = &FactoryCount;
        _factory->GetDescriptor = &FactoryGetDescriptor;
        _factory->Create = &FactoryCreate;
        s_provider = _provider;
        s_descriptor = _descriptor;
    }

    public void Dispose()
    {
        NativeMemory.Free(_factory);
        NativeMemory.Free(_provider);
        NativeMemory.Free(_descriptor);
        foreach (var p in s_strings) Marshal.FreeCoTaskMem(p);
        s_strings.Clear();
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    static byte* Str(string? value)
    {
        if (value == null) return null;
        var p = Marshal.StringToCoTaskMemUTF8(value);
        s_strings.Add(p);
        return (byte*)p;
    }

    ClapPresetIndexResult Index(bool acceptUnlabeled = false) => ClapPresetDiscovery.Index(_factory, PluginId, acceptUnlabeled);

    string MakeFile(string relative)
    {
        var path = Path.Combine(_dir, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "preset");
        return path;
    }

    // ---- テスト ----

    [Fact]
    public void ディレクトリでは宣言した拡張子のファイルだけを渡し_1つのファイルの複数のプリセットを受け取る()
    {
        var a = MakeFile("a.tpreset");
        var b = MakeFile("b.TPRESET");
        MakeFile("readme.txt");
        var d = MakeFile(Path.Combine("sub", "d.tpreset"));
        s_script.Filetypes.Add("tpreset");
        s_script.Locations.Add((ClapConstants.PresetLocationFile, _dir, ClapPresetFlags.IsFactoryContent));
        s_script.Metadata = (_, location) => location == a
            ? [new("Lead", "key1", [PluginId]), new("Pad", "key2", [PluginId])]
            : [new(null, null, [PluginId])];

        var result = Index();

        Assert.Equal([a, b, d], s_script.MetadataCalls.Select(c => c.Location));
        Assert.Equal(["Lead", "Pad", "b", "d"], result.Presets.Select(p => p.Name));
        Assert.Equal(["key1", "key2", null, null], result.Presets.Select(p => p.LoadKey));
        Assert.Equal(a, result.Presets[1].Location);
        Assert.All(result.Presets, p => Assert.Equal(ClapPresetFlags.IsFactoryContent, p.Flags)); // 場所の印を継ぐ
        Assert.All(result.Presets, p => Assert.Equal(ClapConstants.PresetLocationFile, p.LocationKind));
        Assert.False(result.Truncated);
        Assert.Equal(1, s_script.Destroyed);
    }

    [Fact]
    public void 拡張子が空の種類があれば_すべてのファイルを渡す()
    {
        MakeFile("x.aaa");
        MakeFile("y.bbb");
        s_script.Filetypes.Add("");
        s_script.Locations.Add((ClapConstants.PresetLocationFile, _dir, ClapPresetFlags.IsUserContent));
        s_script.Metadata = (_, _) => [new(null, null, [PluginId])];

        Assert.Equal(["x", "y"], Index().Presets.Select(p => p.Name));
    }

    [Fact]
    public void ファイルの場所はそのまま渡し_プラグインの中の場所はnullで渡す()
    {
        var file = MakeFile("bank.tpreset");
        s_script.Filetypes.Add("tpreset");
        s_script.Locations.Add((ClapConstants.PresetLocationFile, file, ClapPresetFlags.None));
        s_script.Locations.Add((ClapConstants.PresetLocationPlugin, null, ClapPresetFlags.IsFactoryContent));
        s_script.Metadata = (kind, _) => kind == ClapConstants.PresetLocationPlugin
            ? [new("Init", "0", [PluginId], ClapPresetFlags.IsFavorite)]
            : [new("Bank 1", "b1", [PluginId])];

        var result = Index();

        Assert.Equal(new (uint, string?)[] { (ClapConstants.PresetLocationFile, file), (ClapConstants.PresetLocationPlugin, null) }, s_script.MetadataCalls);
        var init = result.Presets.Single(p => p.Name == "Init");
        Assert.Null(init.Location);
        Assert.Equal(ClapConstants.PresetLocationPlugin, init.LocationKind);
        Assert.Equal(ClapPresetFlags.IsFavorite, init.Flags); // set_flags は場所の印より優先
    }

    [Fact]
    public void 別のプラグインのプリセットは残らず_IDのないものは1つだけのときに残る()
    {
        s_script.Locations.Add((ClapConstants.PresetLocationPlugin, null, ClapPresetFlags.None));
        s_script.Metadata = (_, _) =>
        [
            new("Mine", "1", [PluginId]),
            new("Other", "2", ["com.example.other"]),
            new("Both", "3", ["com.example.other", PluginId]),
            new("Unlabeled", "4", []),
        ];

        Assert.Equal(["Mine", "Both"], Index(acceptUnlabeled: false).Presets.Select(p => p.Name));
        s_script.MetadataCalls.Clear();
        Assert.Equal(["Mine", "Both", "Unlabeled"], Index(acceptUnlabeled: true).Presets.Select(p => p.Name));
    }

    [Fact]
    public void 上限を超えたら打ち切り_プロバイダーは必ず返す()
    {
        var saved = ClapPresetDiscovery.MaxPresets;
        ClapPresetDiscovery.MaxPresets = 3;
        try
        {
            s_script.Locations.Add((ClapConstants.PresetLocationPlugin, null, ClapPresetFlags.None));
            s_script.Metadata = (_, _) => Enumerable.Range(1, 10).Select(i => new FakePreset($"P{i}", $"{i}", [PluginId]));

            var result = Index();

            Assert.Equal(3, result.Presets.Count);
            Assert.True(result.Truncated);
            Assert.Equal(1, s_script.StoppedByHost); // begin_preset が false を返した
            Assert.Equal(1, s_script.Destroyed);
        }
        finally
        {
            ClapPresetDiscovery.MaxPresets = saved;
        }
    }

    [Fact]
    public void 初期化に失敗したプロバイダーも返し_失敗を記録する()
    {
        s_script.InitResult = false;
        s_script.Locations.Add((ClapConstants.PresetLocationPlugin, null, ClapPresetFlags.None));

        var result = Index();

        Assert.Empty(result.Presets);
        Assert.Empty(s_script.MetadataCalls);
        Assert.Single(result.Errors);
        Assert.Equal(1, s_script.Destroyed);
    }

    [Fact]
    public void ない場所は飛ばす()
    {
        s_script.Locations.Add((ClapConstants.PresetLocationFile, Path.Combine(_dir, "nowhere"), ClapPresetFlags.None));
        Assert.Empty(Index().Presets);
        Assert.Empty(s_script.MetadataCalls);
    }

    [Fact]
    public void UTF8のパスを開けないプラグインには_ANSIのパスで試し直し_失敗の記録は残さない()
    {
        const string folder = "エフェクト類";
        Assert.SkipUnless(Marshal.PtrToStringAnsi(Marshal.StringToHGlobalAnsi(folder)) == folder, "この環境の ANSI のコードページでは、日本語のパスを表せません");
        var file = MakeFile(Path.Combine(folder, "Bass.tpreset"));
        var ascii = MakeFile("Lead.tpreset");
        s_script.OpensPathsAsAnsi = true;
        s_script.Filetypes.Add("tpreset");
        s_script.Locations.Add((ClapConstants.PresetLocationFile, _dir, ClapPresetFlags.None));
        s_script.Metadata = (_, _) => [new(null, null, [PluginId])];

        var result = Index();

        // 日本語のパスは、ANSI で試し直して読めた。ASCII だけのパスは、1 回で読めた
        // (パスの順に渡すので、ASCII の「Lead」が先)
        Assert.Equal([ascii, file], result.Presets.Select(p => p.Location));
        Assert.Equal(["Lead", "Bass"], result.Presets.Select(p => p.Name));
        Assert.Empty(result.Errors);
        Assert.Equal([ascii, file], s_script.MetadataCalls.Select(c => c.Location)); // 偽物が開けたものだけを記録する
    }

    [Fact]
    public void プラグインから受け取ったパスは_UTF8でなければANSIとして読む()
    {
        const string path = @"D:\エフェクト類\a.fxp";
        Assert.SkipUnless(Marshal.PtrToStringAnsi(Marshal.StringToHGlobalAnsi(path)) == path, "この環境の ANSI のコードページでは、日本語のパスを表せません");
        var ansi = Utf8.AllocateAnsiPath(path);
        Assert.True(ansi != null);
        try { Assert.Equal(path, Utf8.ReadPath(ansi)); }
        finally { Marshal.FreeHGlobal((nint)ansi); }
        Assert.Equal(path, Utf8.ReadPath(Str(path)));
        Assert.True(Utf8.AllocateAnsiPath(@"C:\ascii\only.fxp") == null); // ASCII だけなら、試し直さない
    }

    // ---- プログラムへの写し ----

    static ClapPreset Preset(string name, string? location, string? loadKey, uint kind = ClapConstants.PresetLocationFile) =>
        new(name, kind, location, loadKey, ClapPresetFlags.None, [PluginId], null, null);

    [Fact]
    public void 同じ名前のプリセットには_ファイル名かload_keyを添える()
    {
        var list = new ClapPresetList(
        [
            Preset("Init", @"C:\p\Factory.bank", "1"),
            Preset("Init", @"C:\p\User.bank", "1"),
            Preset("Lead", @"C:\p\Lead.preset", null),
            Preset("Pad", null, "pad-a", ClapConstants.PresetLocationPlugin),
            Preset("Pad", null, "pad-b", ClapConstants.PresetLocationPlugin),
            Preset("Bass", @"C:\p\x.bank", "1"),
            Preset("Bass", @"C:\q\x.bank", "2"),
        ]);

        Assert.Equal(["Init (Factory)", "Init (User)", "Lead", "Pad (pad-a)", "Pad (pad-b)", "Bass (x)", "Bass (x) (2)"], list.Names);
    }

    [Fact]
    public void 読み込まれたプリセットの番号を_場所とload_keyで探す()
    {
        var list = new ClapPresetList(
        [
            Preset("A", @"C:\Presets\Bank.bank", "1"),
            Preset("B", @"C:\Presets\Bank.bank", "2"),
            Preset("C", null, "c", ClapConstants.PresetLocationPlugin),
            Preset("D", @"C:\Presets\D.preset", null),
        ]);

        Assert.Equal(1, list.IndexOf(ClapConstants.PresetLocationFile, @"c:\presets\BANK.bank", "2")); // パスは大文字小文字を区別しない
        Assert.Equal(2, list.IndexOf(ClapConstants.PresetLocationPlugin, null, "c"));
        Assert.Equal(3, list.IndexOf(ClapConstants.PresetLocationFile, @"C:\Presets\D.preset", null));
        Assert.Equal(3, list.IndexOf(ClapConstants.PresetLocationFile, @"C:\Presets\D.preset", "")); // 空の load_key は、なしと同じ
        Assert.Equal(-1, list.IndexOf(ClapConstants.PresetLocationFile, @"C:\Presets\Bank.bank", "9"));
        Assert.Equal(-1, list.IndexOf(ClapConstants.PresetLocationPlugin, null, "1"));
    }

    // ---- 偽のファクトリーとプロバイダー ----

    static ClapPresetDiscoveryProvider* s_provider;
    static ClapPresetDiscoveryProviderDescriptor* s_descriptor;

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    static uint FactoryCount(ClapPresetDiscoveryFactory* factory) => 1;

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    static ClapPresetDiscoveryProviderDescriptor* FactoryGetDescriptor(ClapPresetDiscoveryFactory* factory, uint index) => index == 0 ? s_descriptor : null;

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    static ClapPresetDiscoveryProvider* FactoryCreate(ClapPresetDiscoveryFactory* factory, ClapPresetDiscoveryIndexer* indexer, byte* id)
    {
        // create の中では indexer を呼ばない決まり。init で使うので覚える
        s_indexer = indexer;
        return s_provider;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    static byte ProviderInit(ClapPresetDiscoveryProvider* provider)
    {
        var indexer = s_indexer;
        foreach (var extension in s_script.Filetypes)
        {
            var filetype = new ClapPresetDiscoveryFiletype { Name = Str("Preset"), FileExtension = Str(extension) };
            indexer->DeclareFiletype(indexer, &filetype);
        }
        foreach (var (kind, path, flags) in s_script.Locations)
        {
            var location = new ClapPresetDiscoveryLocation { Flags = flags, Name = Str("Location"), Kind = kind, Location = Str(path) };
            indexer->DeclareLocation(indexer, &location);
        }
        return s_script.InitResult ? (byte)1 : (byte)0;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    static void ProviderDestroy(ClapPresetDiscoveryProvider* provider) => s_script.Destroyed++;

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    static byte ProviderGetMetadata(ClapPresetDiscoveryProvider* provider, uint kind, byte* location, ClapPresetDiscoveryMetadataReceiver* receiver)
    {
        var path = location == null ? null : Marshal.PtrToStringUTF8((nint)location);
        if (s_script.OpensPathsAsAnsi && location != null)
        {
            var bytes = MemoryMarshal.CreateReadOnlySpanFromNullTerminated(location);
            var ascii = !bytes.ContainsAnyInRange((byte)0x80, (byte)0xFF);
            if (!ascii && System.Text.Unicode.Utf8.IsValid(bytes))
            {
                receiver->OnError(receiver, 2, Str("Unable to open file"));
                return 0;
            }
            path = Marshal.PtrToStringAnsi((nint)location);
        }
        s_script.MetadataCalls.Add((kind, path));
        foreach (var preset in s_script.Metadata(kind, path))
        {
            if (receiver->BeginPreset(receiver, Str(preset.Name), Str(preset.LoadKey)) == 0)
            {
                s_script.StoppedByHost++;
                break;
            }
            foreach (var id in preset.ClapIds)
            {
                var pluginId = new ClapUniversalPluginId { Abi = Str("clap"), Id = Str(id) };
                receiver->AddPluginId(receiver, &pluginId);
            }
            // ほかの形式の ID は、判断に使わない
            var vst3 = new ClapUniversalPluginId { Abi = Str("vst3"), Id = Str("123e4567-e89b-12d3-a456-426614174000") };
            receiver->AddPluginId(receiver, &vst3);
            if (preset.Flags is { } flags) receiver->SetFlags(receiver, (uint)flags);
            receiver->AddCreator(receiver, Str("Tester"));
        }
        return 1;
    }
}
