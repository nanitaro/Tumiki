// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Tumiki.Clap.Interop;

namespace Tumiki.Clap;

/// <summary>
/// preset-discovery で見つけたプリセット 1 つ。読み込むときは、LocationKind / Location / LoadKey をそのまま preset-load に渡す。
/// </summary>
/// <param name="LocationKind">ClapConstants.PresetLocationFile か PresetLocationPlugin。</param>
/// <param name="Location">FILE ならプリセットのファイルのパス。PLUGIN なら null。</param>
/// <param name="LoadKey">1 つのファイル (やプラグイン) に複数のプリセットが入っているときの、中の場所。なければ null。</param>
public sealed record ClapPreset(
    string Name, uint LocationKind, string? Location, string? LoadKey, ClapPresetFlags Flags,
    IReadOnlyList<string> PluginIds, string? Creator, string? Description)
{
    /// <summary>preset-load の loaded で知らされた場所と、同じプリセットか。</summary>
    public bool Matches(uint kind, string? location, string? loadKey) =>
        kind == LocationKind
        && (kind != ClapConstants.PresetLocationFile || SamePath(location, Location))
        && (loadKey ?? "") == (LoadKey ?? "");

    static bool SamePath(string? a, string? b)
    {
        if (a == null || b == null) return a == b;
        try { return string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase); }
        catch { return string.Equals(a, b, StringComparison.OrdinalIgnoreCase); }
    }
}

/// <summary>一覧を作った結果。Errors はプラグインが知らせた失敗 (読めないファイルなど)。Truncated は、上限で打ち切ったか。</summary>
public sealed record ClapPresetIndexResult(IReadOnlyList<ClapPreset> Presets, IReadOnlyList<string> Errors, bool Truncated)
{
    public static ClapPresetIndexResult Empty { get; } = new([], [], false);
}

/// <summary>
/// CLAP の preset-discovery (clap.preset-discovery-factory/2) で、プラグインのプリセットの一覧を作る。
/// 流れ: プロバイダーを作る → init (中で、ファイルの種類と場所を宣言してくる) → 場所ごとに get_metadata (プリセットを 1 つずつ知らせてくる) → destroy。
/// FILE の場所がディレクトリなら、宣言された拡張子のファイルを、ホストが探して 1 つずつ渡す決まり。
/// ファクトリーはスレッドセーフなので、裏のスレッドで呼んでよい (プラグインのインスタンスとは別に動く)。
/// </summary>
public static unsafe class ClapPresetDiscovery
{
    /// <summary>get_metadata に渡すファイルの数の上限。</summary>
    internal static int MaxFiles { get; set; } = 20_000;

    /// <summary>受け取るプリセットの数の上限。</summary>
    internal static int MaxPresets { get; set; } = 20_000;

    /// <summary>一覧作りに使う時間の上限 (変なプラグインで、いつまでも終わらないことがないように)。</summary>
    internal static TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(30);

    const int MaxErrors = 100;
    const int MaxProviders = 64;

    /// <summary>
    /// .clap のプリセットのうち、pluginId のプラグインのものを集める。ファクトリーがなければ空。
    /// プラグイン ID の付かないプリセットは、.clap の中のプラグインが 1 つだけのときだけ、そのプラグインのものとみなす。
    /// </summary>
    public static ClapPresetIndexResult Index(ClapModule module, string pluginId, CancellationToken cancellation = default)
    {
        var factory = (ClapPresetDiscoveryFactory*)module.GetFactory(ClapConstants.PresetDiscoveryFactoryId);
        if (factory == null) factory = (ClapPresetDiscoveryFactory*)module.GetFactory(ClapConstants.PresetDiscoveryFactoryIdCompat);
        if (factory == null) return ClapPresetIndexResult.Empty;
        return Index(factory, pluginId, acceptUnlabeled: module.GetDescriptors().Count == 1, cancellation);
    }

    internal static ClapPresetIndexResult Index(ClapPresetDiscoveryFactory* factory, string pluginId, bool acceptUnlabeled, CancellationToken cancellation = default)
    {
        var session = new Session(pluginId, acceptUnlabeled, cancellation);
        var handle = GCHandle.Alloc(session);
        var indexer = (ClapPresetDiscoveryIndexer*)NativeMemory.AllocZeroed((nuint)sizeof(ClapPresetDiscoveryIndexer));
        var receiver = (ClapPresetDiscoveryMetadataReceiver*)NativeMemory.AllocZeroed((nuint)sizeof(ClapPresetDiscoveryMetadataReceiver));
        var name = Utf8.Allocate("Tumiki");
        var empty = Utf8.Allocate("");
        try
        {
            indexer->ClapVersion = ClapVersion.Current;
            indexer->Name = name;
            indexer->Vendor = name;
            indexer->Url = empty;
            indexer->Version = empty;
            indexer->IndexerData = (void*)GCHandle.ToIntPtr(handle);
            indexer->DeclareFiletype = &DeclareFiletype;
            indexer->DeclareLocation = &DeclareLocation;
            indexer->DeclareSoundpack = &DeclareSoundpack;
            indexer->GetExtension = &IndexerGetExtension;

            receiver->ReceiverData = (void*)GCHandle.ToIntPtr(handle);
            receiver->OnError = &OnError;
            receiver->BeginPreset = &BeginPreset;
            receiver->AddPluginId = &AddPluginId;
            receiver->SetSoundpackId = &IgnoreText;
            receiver->SetFlags = &SetFlags;
            receiver->AddCreator = &AddCreator;
            receiver->SetDescription = &SetDescription;
            receiver->SetTimestamps = &SetTimestamps;
            receiver->AddFeature = &IgnoreText;
            receiver->AddExtraInfo = &AddExtraInfo;

            var count = Math.Min(factory->Count(factory), (uint)MaxProviders);
            for (uint i = 0; i < count && !session.Stopped; i++)
            {
                var desc = factory->GetDescriptor(factory, i);
                if (desc == null || desc->Id == null || !desc->ClapVersion.IsCompatible) continue;
                IndexProvider(factory, desc, indexer, receiver, session);
            }
        }
        finally
        {
            NativeMemory.Free(name);
            NativeMemory.Free(empty);
            NativeMemory.Free(receiver);
            NativeMemory.Free(indexer);
            handle.Free();
        }
        return session.Result();
    }

    static void IndexProvider(ClapPresetDiscoveryFactory* factory, ClapPresetDiscoveryProviderDescriptor* desc,
        ClapPresetDiscoveryIndexer* indexer, ClapPresetDiscoveryMetadataReceiver* receiver, Session session)
    {
        session.BeginProvider();
        var provider = factory->Create(factory, indexer, desc->Id);
        if (provider == null) return;
        try
        {
            if (provider->Init(provider) == 0)
            {
                session.AddError($"プロバイダー「{Utf8.Read(desc->Name)}」を初期化できませんでした");
                return;
            }
            // 宣言は init の中で終わっている。巡っている間に増えても、拾わない (写しを回す)
            foreach (var location in session.Locations.ToArray())
            {
                if (session.Stopped) break;
                if (location.Kind == ClapConstants.PresetLocationPlugin) GetMetadata(provider, receiver, session, location, null);
                else if (File.Exists(location.Path)) GetMetadata(provider, receiver, session, location, location.Path);
                else if (Directory.Exists(location.Path))
                    foreach (var file in session.EnumeratePresetFiles(location.Path!))
                    {
                        if (session.Stopped) break;
                        GetMetadata(provider, receiver, session, location, file);
                    }
            }
        }
        finally
        {
            // create で作ったプロバイダーは、ホストが destroy で返す決まり (途中で失敗しても)
            provider->Destroy(provider);
        }
    }

    static void GetMetadata(ClapPresetDiscoveryProvider* provider, ClapPresetDiscoveryMetadataReceiver* receiver, Session session, Location location, string? path)
    {
        if (path != null && !session.CountFile()) return;
        var mark = session.Mark();
        if (Call(provider, receiver, session, location, path, path == null ? null : Utf8.Allocate(path), ansi: false)) return;
        // UTF-8 のパスで断られたら、ANSI のパスでもう一度試す (受け取ったパスを ANSI として開くプラグインのため)。
        // うまくいったら、1 回目の失敗の記録 (と、途中まで受け取ったもの) は捨てる
        if (path != null && Utf8.AllocateAnsiPath(path) is var ansi && ansi != null)
        {
            var retry = session.Mark();
            if (Call(provider, receiver, session, location, path, ansi, ansi: true)) session.Rollback(mark, keepFrom: retry);
            // 試し直しも失敗したら、1 回目 (UTF-8) の記録だけを残す (プラグインが返す ANSI のパスは、記録では文字化けするため)
            else session.Rollback(retry, keepFrom: session.Mark());
        }
    }

    /// <summary>get_metadata を 1 回呼ぶ。渡したパス (native) は、ここで解放する。</summary>
    static bool Call(ClapPresetDiscoveryProvider* provider, ClapPresetDiscoveryMetadataReceiver* receiver, Session session, Location location, string? path, byte* native, bool ansi)
    {
        session.BeginLocation(location, path);
        try
        {
            if (provider->GetMetadata(provider, location.Kind, native, receiver) != 0 && !session.LocationFailed) return true;
            session.AddError(path == null ? "プラグインの中のプリセットを読めませんでした" : $"プリセットを読めませんでした: {path}");
            return false;
        }
        finally
        {
            if (native != null)
            {
                if (ansi) Marshal.FreeHGlobal((nint)native);
                else NativeMemory.Free(native);
            }
            session.EndLocation();
        }
    }

    // ---- 受け取り ----

    /// <summary>宣言された場所。</summary>
    sealed record Location(uint Kind, string? Path, ClapPresetFlags Flags);

    /// <summary>1 回の一覧作りの状態。indexer と receiver の関数から、GCHandle で見つける。</summary>
    sealed class Session(string pluginId, bool acceptUnlabeled, CancellationToken cancellation)
    {
        readonly Stopwatch _clock = Stopwatch.StartNew();
        readonly List<ClapPreset> _presets = [];
        readonly List<string> _errors = [];
        readonly HashSet<string> _extensions = new(StringComparer.OrdinalIgnoreCase);
        bool _allFiles;
        int _files;
        bool _truncated;
        bool _limitReached;

        // いま get_metadata に渡している場所
        Location? _location;
        string? _path;
        // 組み立て中のプリセット
        Builder? _current;

        sealed class Builder
        {
            public string? Name;
            public string? LoadKey;
            public ClapPresetFlags Flags;
            public readonly List<string> PluginIds = [];
            public string? Creator;
            public string? Description;
        }

        public List<Location> Locations { get; } = [];

        /// <summary>取り消し・時間切れ・上限のどれかで、やめるべきか。</summary>
        public bool Stopped
        {
            get
            {
                if (_limitReached) return true;
                if (!cancellation.IsCancellationRequested && _clock.Elapsed <= Timeout) return false;
                _truncated = true;
                return true;
            }
        }

        public void BeginProvider()
        {
            Locations.Clear();
            _extensions.Clear();
            _allFiles = false;
        }

        public void DeclareFiletype(string? extension)
        {
            if (string.IsNullOrEmpty(extension)) _allFiles = true;
            else _extensions.Add(extension.TrimStart('.'));
        }

        public void DeclareLocation(uint kind, string? path, ClapPresetFlags flags)
        {
            if (kind == ClapConstants.PresetLocationPlugin) Locations.Add(new Location(kind, null, flags));
            else if (kind == ClapConstants.PresetLocationFile && !string.IsNullOrEmpty(path)) Locations.Add(new Location(kind, path, flags));
        }

        /// <summary>ディレクトリの中の、宣言された種類のファイル (順番が毎回同じになるよう、パスの順に並べる)。</summary>
        public IEnumerable<string> EnumeratePresetFiles(string directory)
        {
            var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.Hidden | FileAttributes.System };
            var files = new List<string>();
            try
            {
                foreach (var file in Directory.EnumerateFiles(directory, "*", options))
                {
                    if (!_allFiles && !_extensions.Contains(Path.GetExtension(file).TrimStart('.'))) continue;
                    files.Add(file);
                    if (files.Count >= MaxFiles) break;
                }
            }
            catch (Exception ex)
            {
                AddError($"フォルダを読めませんでした: {directory} ({ex.Message})");
            }
            files.Sort(StringComparer.OrdinalIgnoreCase);
            return files;
        }

        public bool CountFile()
        {
            if (++_files <= MaxFiles) return true;
            _truncated = _limitReached = true;
            return false;
        }

        // いまの場所で、プラグインが知らせた失敗と、受け取ったプリセットの数
        int _locationErrors;
        int _locationPresets;

        public void BeginLocation(Location location, string? path)
        {
            _location = location;
            _path = path;
            _current = null;
            _locationErrors = 0;
            _locationPresets = 0;
        }

        /// <summary>get_metadata が true を返しても、失敗だけを知らせてプリセットを 1 つも渡さなかったら、読めなかったとみなす。</summary>
        public bool LocationFailed => _locationErrors > 0 && _locationPresets == 0;

        public void OnPluginError(string message)
        {
            _locationErrors++;
            AddError(message);
        }

        public (int Presets, int Errors) Mark() => (_presets.Count, _errors.Count);

        /// <summary>mark から keepFrom までに増えたもの (1 回目の試しの分) を捨てる。keepFrom より後 (試し直しの分) は残す。</summary>
        public void Rollback((int Presets, int Errors) mark, (int Presets, int Errors) keepFrom)
        {
            _presets.RemoveRange(mark.Presets, Math.Max(0, Math.Min(keepFrom.Presets, _presets.Count) - mark.Presets));
            _errors.RemoveRange(mark.Errors, Math.Max(0, Math.Min(keepFrom.Errors, _errors.Count) - mark.Errors));
        }

        public void EndLocation()
        {
            Finish();
            _location = null;
            _path = null;
        }

        public bool BeginPreset(string? name, string? loadKey)
        {
            Finish();
            if (_location == null || Stopped) return false;
            if (_presets.Count >= MaxPresets)
            {
                _truncated = _limitReached = true;
                return false;
            }
            _current = new Builder { Name = name, LoadKey = string.IsNullOrEmpty(loadKey) ? null : loadKey, Flags = _location.Flags };
            _locationPresets++;
            return true;
        }

        /// <summary>ほかの形式 (vst3 など) の ID は、どのプラグインのものかの判断には使わない。</summary>
        public void AddPluginId(string abi, string id)
        {
            if (_current != null && abi == "clap") _current.PluginIds.Add(id);
        }

        public void SetFlags(ClapPresetFlags flags)
        {
            if (_current != null) _current.Flags = flags;
        }

        public void SetCreator(string creator)
        {
            if (_current != null) _current.Creator ??= creator;
        }

        public void SetDescription(string description)
        {
            if (_current != null) _current.Description = description;
        }

        /// <summary>組み立て中のプリセットを、このプラグインのものなら一覧に入れる。</summary>
        void Finish()
        {
            var b = _current;
            _current = null;
            if (b == null || _location == null) return;
            var mine = b.PluginIds.Contains(pluginId) || (b.PluginIds.Count == 0 && acceptUnlabeled);
            if (!mine) return;
            var name = !string.IsNullOrWhiteSpace(b.Name) ? b.Name!
                : _path != null ? Path.GetFileNameWithoutExtension(_path)
                : b.LoadKey ?? "プリセット";
            _presets.Add(new ClapPreset(name, _location.Kind, _path, b.LoadKey, b.Flags, [.. b.PluginIds], b.Creator, b.Description));
        }

        public void AddError(string message)
        {
            if (_errors.Count < MaxErrors) _errors.Add(message);
        }

        public ClapPresetIndexResult Result() => new([.. _presets], [.. _errors], _truncated);
    }

    static Session? SessionOf(void* data) => data == null ? null : GCHandle.FromIntPtr((nint)data).Target as Session;

    static string? Text(byte* p) => p == null ? null : Utf8.Read(p);

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    static byte DeclareFiletype(ClapPresetDiscoveryIndexer* indexer, ClapPresetDiscoveryFiletype* filetype)
    {
        try
        {
            if (indexer == null || filetype == null || SessionOf(indexer->IndexerData) is not { } session) return 0;
            session.DeclareFiletype(Text(filetype->FileExtension));
            return 1;
        }
        catch { return 0; }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    static byte DeclareLocation(ClapPresetDiscoveryIndexer* indexer, ClapPresetDiscoveryLocation* location)
    {
        try
        {
            if (indexer == null || location == null || SessionOf(indexer->IndexerData) is not { } session) return 0;
            session.DeclareLocation(location->Kind, location->Location == null ? null : Utf8.ReadPath(location->Location), location->Flags);
            return 1;
        }
        catch { return 0; }
    }

    // サウンドパック (プリセットの集まりの説明) は、一覧には使わない
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    static byte DeclareSoundpack(ClapPresetDiscoveryIndexer* indexer, ClapPresetDiscoverySoundpack* soundpack) => 1;

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    static void* IndexerGetExtension(ClapPresetDiscoveryIndexer* indexer, byte* id) => null;

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    static void OnError(ClapPresetDiscoveryMetadataReceiver* receiver, int osError, byte* message)
    {
        try
        {
            if (receiver != null && SessionOf(receiver->ReceiverData) is { } session)
                session.OnPluginError(Text(message) is { Length: > 0 } text ? text : $"プリセットの読み込みに失敗しました (OS のエラー {osError})");
        }
        catch { }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    static byte BeginPreset(ClapPresetDiscoveryMetadataReceiver* receiver, byte* name, byte* loadKey)
    {
        try
        {
            return receiver != null && SessionOf(receiver->ReceiverData) is { } session && session.BeginPreset(Text(name), Text(loadKey)) ? (byte)1 : (byte)0;
        }
        catch { return 0; }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    static void AddPluginId(ClapPresetDiscoveryMetadataReceiver* receiver, ClapUniversalPluginId* id)
    {
        try
        {
            if (receiver != null && id != null && SessionOf(receiver->ReceiverData) is { } session && id->Abi != null && id->Id != null)
                session.AddPluginId(Utf8.Read(id->Abi), Utf8.Read(id->Id));
        }
        catch { }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    static void SetFlags(ClapPresetDiscoveryMetadataReceiver* receiver, uint flags)
    {
        try
        {
            if (receiver != null && SessionOf(receiver->ReceiverData) is { } session) session.SetFlags((ClapPresetFlags)flags);
        }
        catch { }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    static void AddCreator(ClapPresetDiscoveryMetadataReceiver* receiver, byte* creator)
    {
        try
        {
            if (receiver != null && creator != null && SessionOf(receiver->ReceiverData) is { } session) session.SetCreator(Utf8.Read(creator));
        }
        catch { }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    static void SetDescription(ClapPresetDiscoveryMetadataReceiver* receiver, byte* description)
    {
        try
        {
            if (receiver != null && description != null && SessionOf(receiver->ReceiverData) is { } session) session.SetDescription(Utf8.Read(description));
        }
        catch { }
    }

    // 作った時刻・変えた時刻、サウンドパック、特徴 (features)、そのほかの情報は、いまは使わない
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    static void SetTimestamps(ClapPresetDiscoveryMetadataReceiver* receiver, ulong created, ulong modified) { }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    static void IgnoreText(ClapPresetDiscoveryMetadataReceiver* receiver, byte* text) { }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    static void AddExtraInfo(ClapPresetDiscoveryMetadataReceiver* receiver, byte* key, byte* value) { }
}
