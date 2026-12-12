// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Text.Json;
using NAudio.Vst3;
using Tumiki.Core.Logging;
using Tumiki.Core.Plugins;
using Tumiki.Dx;
using Tumiki.Lv2;
using Tumiki.Plugins.Resources;

namespace Tumiki.Plugins.Scanning;

/// <summary>スキャンの結果。読み込めなかったファイルは Failures に入る。</summary>
public sealed record ScanResult(IReadOnlyList<PluginInfo> Plugins, IReadOnlyList<(string Path, string Error)> Failures);

/// <summary>
/// インストールされている VST3 / VST2 / CLAP / DirectX (DX / DXi) / LV2 を探す。プラグインを読み込む作業は Tumiki.PluginHost.exe (別プロセス) に任せ、
/// 落ちたり固まったりしてもアプリ本体は影響を受けない。結果はファイルの更新時刻をキーにキャッシュする。
/// DirectX プラグインは、登録 (レジストリ) だけで分かるので、読み込まずに、毎回レジストリから一覧を作る (キャッシュに入れない)。
/// LV2 は、バンドルの中の説明 (.ttl) だけで分かるので、DLL を読み込まずに、ここで読む。
/// </summary>
public sealed class PluginScanService
{
    readonly PluginScanHost _host;
    readonly string _cachePath;
    readonly string _searchSettingsPath;
    Dictionary<string, PluginFileScan> _cache = new(StringComparer.OrdinalIgnoreCase);

    /// <param name="hostDirectory">x64 ホストと PluginHost_x86 フォルダがある場所 (既定: 本体の実行ファイルの隣)。</param>
    /// <param name="dataDirectory">キャッシュと検索フォルダの設定の置き場 (既定: 実行ファイルの隣の UserData)。</param>
    public PluginScanService(string? hostDirectory = null, string? dataDirectory = null)
    {
        _host = new PluginScanHost(hostDirectory ?? AppContext.BaseDirectory);
        var data = dataDirectory ?? Path.Combine(AppContext.BaseDirectory, "UserData");
        _cachePath = Path.Combine(data, "plugincache.json");
        _searchSettingsPath = Path.Combine(data, "searchpaths.json");
        LoadCache();
        LoadSearchSettings();
    }

    /// <summary>ユーザーが追加した検索フォルダ。VST3、VST2、CLAP、LV2 のすべてを探す。</summary>
    public List<string> ExtraSearchPaths { get; } = [];

    /// <summary>外した検索フォルダ (既定のものも、追加したものも)。スキャンでは探さない。</summary>
    public List<string> DisabledSearchPaths { get; } = [];

    /// <summary>既定の VST3 の検索フォルダのうち、存在するもの (外したものも含む)。</summary>
    public IEnumerable<string> DefaultVst3SearchPaths()
    {
        var paths = new List<string>(Vst3PluginScanner.DefaultSearchPaths)
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonProgramFilesX86), "VST3"),
        };
        return paths.Where(Directory.Exists).Distinct(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>VST3 を探すフォルダ (既定のうち外していないものと、追加したもの)。</summary>
    public IEnumerable<string> SearchPaths() => Combine(DefaultVst3SearchPaths());

    /// <summary>VST2 を探すフォルダ (既定のうち外していないものと、追加したもの)。</summary>
    public IEnumerable<string> Vst2SearchPaths() => Combine(DefaultVst2SearchPaths());

    /// <summary>CLAP を探すフォルダ (既定のうち外していないものと、追加したもの)。</summary>
    public IEnumerable<string> ClapSearchPaths() => Combine(DefaultClapSearchPaths());

    /// <summary>
    /// 既定の CLAP の検索フォルダ (外したものも含む)。CLAP の決まり (clap/entry.h) では、%COMMONPROGRAMFILES%\CLAP、
    /// 利用者ごとの %LOCALAPPDATA%\Programs\Common\CLAP、環境変数 CLAP_PATH (; 区切り) のフォルダ。
    /// 決まりの場所と CLAP_PATH は、フォルダが無くても返す (検索フォルダの画面で、どこに置けば見つかるかを見せるため。
    /// スキャンでは <see cref="Combine"/> が無いフォルダを除く)。32bit 用に足した Common Files (x86)\CLAP は決まりの外なので、あるときだけ。
    /// </summary>
    public IEnumerable<string> DefaultClapSearchPaths()
    {
        var paths = new List<string>
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonProgramFiles), "CLAP"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Common", "CLAP"),
        };
        var x86 = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonProgramFilesX86), "CLAP");
        if (Directory.Exists(x86)) paths.Insert(1, x86);
        if (Environment.GetEnvironmentVariable("CLAP_PATH") is { Length: > 0 } clapPath)
            paths.AddRange(clapPath.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Where(Path.IsPathFullyQualified));
        // GetFolderPath が空を返す環境 (フォルダの設定が無いなど) で、相対パスの "CLAP" を既定にしない
        return paths.Where(Path.IsPathFullyQualified).Distinct(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>フォルダの中の .clap (CLAP のエントリポイント clap_entry を輸出する DLL) を選ぶ。</summary>
    public static IEnumerable<string> EnumerateClapCandidates(string directory)
    {
        var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, MatchCasing = MatchCasing.CaseInsensitive };
        foreach (var file in Directory.EnumerateFiles(directory, "*.clap", options))
        {
            if (PeInfo.GetBitness(file) != 0 && PeInfo.ExportsAny(file, "clap_entry")) yield return file;
        }
    }

    /// <summary>LV2 を探すフォルダ (既定のうち外していないものと、追加したもの)。</summary>
    public IEnumerable<string> Lv2SearchPaths() => Combine(DefaultLv2SearchPaths());

    /// <summary>
    /// 既定の LV2 の検索フォルダ (外したものも含む)。LV2 の決まり (Filesystem Hierarchy Standard) では、ユーザーごとの %APPDATA%\LV2、
    /// システム全体の %COMMONPROGRAMFILES%\LV2、環境変数 LV2_PATH (; 区切り) のフォルダ。
    /// 決まりの場所と LV2_PATH は、フォルダが無くても返す (検索フォルダの画面で、どこに置けば見つかるかを見せるため。
    /// スキャンでは <see cref="Combine"/> が無いフォルダを除く)。32bit 用に足した Common Files (x86)\LV2 は決まりの外なので、あるときだけ。
    /// </summary>
    public IEnumerable<string> DefaultLv2SearchPaths()
    {
        var paths = new List<string>
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "LV2"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonProgramFiles), "LV2"),
        };
        var x86 = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonProgramFilesX86), "LV2");
        if (Directory.Exists(x86)) paths.Add(x86);
        if (Environment.GetEnvironmentVariable("LV2_PATH") is { Length: > 0 } lv2Path)
            paths.AddRange(lv2Path.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Where(Path.IsPathFullyQualified));
        // GetFolderPath が空を返す環境 (フォルダの設定が無いなど) で、相対パスの "LV2" を既定にしない
        return paths.Where(Path.IsPathFullyQualified).Distinct(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>フォルダの中の LV2 のバンドル (manifest.ttl のある .lv2 フォルダ)。指定したフォルダ自身がバンドルなら、それも返す。</summary>
    public static IEnumerable<string> EnumerateLv2Bundles(string directory)
    {
        var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, MatchCasing = MatchCasing.CaseInsensitive };
        var root = Path.TrimEndingDirectorySeparator(directory);
        return Directory.EnumerateDirectories(root, "*.lv2", options).Prepend(root)
            .Where(d => d.EndsWith(".lv2", StringComparison.OrdinalIgnoreCase) && File.Exists(Path.Combine(d, Lv2Bundle.ManifestName)));
    }

    /// <summary>LV2 のバンドルの中のファイルか。</summary>
    static bool IsInsideLv2Bundle(string file)
    {
        for (var folder = Path.GetDirectoryName(file); !string.IsNullOrEmpty(folder); folder = Path.GetDirectoryName(folder))
            if (folder.EndsWith(".lv2", StringComparison.OrdinalIgnoreCase) && File.Exists(Path.Combine(folder, Lv2Bundle.ManifestName))) return true;
        return false;
    }

    /// <summary>
    /// バンドル 1 つを読む。DLL のないプラグインと、説明の壊れたプラグインは、理由を Error に入れ、残りは一覧に出す。
    /// プリセットだけのバンドル (プラグインなし) は、失敗にしない。
    /// </summary>
    static PluginFileScan ScanLv2(string path, long ticks)
    {
        try
        {
            var bundle = Lv2Bundle.Load(path);
            var errors = bundle.Failures.Select(f => $"{f.Uri}: {f.Error}").ToList();
            var classes = new List<PluginClassEntry>();
            var bitness = 0;
            foreach (var plugin in bundle.Plugins)
            {
                var bits = File.Exists(plugin.BinaryPath) ? PeInfo.GetBitness(plugin.BinaryPath) : 0;
                if (bits == 0)
                {
                    errors.Add($"{plugin.Name}: {(File.Exists(plugin.BinaryPath) ? Strings.Scan_UnsupportedArchitecture : Strings.Scan_BinaryMissing)}");
                    continue;
                }
                if (bitness == 0) bitness = bits;
                var kind = plugin.Kind switch
                {
                    Lv2Kind.Instrument => PluginKind.Instrument,
                    Lv2Kind.MidiEffect => PluginKind.MidiEffect,
                    Lv2Kind.Effect => PluginKind.Effect,
                    _ => PluginKind.Other,
                };
                classes.Add(new PluginClassEntry(plugin.Uri, plugin.Name, plugin.Vendor, string.Join("|", plugin.Classes), kind, plugin.Ui != null));
            }
            // 同じ理由が何十個も並ぶことがあるので、はじめの 3 つだけ
            var error = errors.Count == 0 ? null : string.Join(" / ", errors.Take(3)) + (errors.Count > 3 ? " …" : "");
            return new PluginFileScan(path, ticks, bitness, classes, error);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            return new PluginFileScan(path, ticks, 0, [], ex.Message);
        }
    }

    /// <summary>バンドルの中の .ttl と DLL の、いちばん新しい更新時刻。数が変わったことも分かるように、数も足す。</summary>
    static long Lv2Ticks(string path)
    {
        long newest = 0, count = 0;
        var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, MaxRecursionDepth = 4 };
        foreach (var file in new DirectoryInfo(path).EnumerateFiles("*", options))
        {
            if (file.Extension.ToLowerInvariant() is not (".ttl" or ".dll")) continue;
            newest = Math.Max(newest, file.LastWriteTimeUtc.Ticks);
            count++;
        }
        return newest + count;
    }

    IEnumerable<string> Combine(IEnumerable<string> defaults) =>
        defaults.Concat(ExtraSearchPaths)
            .Where(p => !DisabledSearchPaths.Contains(p, StringComparer.OrdinalIgnoreCase))
            .Where(Directory.Exists).Distinct(StringComparer.OrdinalIgnoreCase);

    /// <summary>既定の VST2 の検索フォルダのうち、存在するもの (外したものも含む)。VST2 には決まった場所がないので、レジストリと、よく使われるフォルダを調べる。</summary>
    public IEnumerable<string> DefaultVst2SearchPaths()
    {
        var paths = new List<string>();
        foreach (var key in new[] { @"SOFTWARE\VST", @"SOFTWARE\WOW6432Node\VST" })
        {
            foreach (var hive in new[] { Microsoft.Win32.Registry.LocalMachine, Microsoft.Win32.Registry.CurrentUser })
            {
                try
                {
                    using var k = hive.OpenSubKey(key);
                    if (k?.GetValue("VSTPluginsPath") is string p && p.Length > 0) paths.Add(Environment.ExpandEnvironmentVariables(p));
                }
                catch
                {
                    // 読めないキーは飛ばす
                }
            }
        }

        foreach (var root in new[] { Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86, Environment.SpecialFolder.CommonProgramFiles, Environment.SpecialFolder.CommonProgramFilesX86 })
        {
            var folder = Environment.GetFolderPath(root);
            paths.Add(Path.Combine(folder, "VstPlugins"));
            paths.Add(Path.Combine(folder, "Steinberg", "VstPlugins"));
            paths.Add(Path.Combine(folder, "VST2"));
            paths.Add(Path.Combine(folder, "VSTPlugins"));
        }
        return paths.Where(Directory.Exists).Distinct(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>フォルダの中から、VST2 のプラグインらしい DLL (VSTPluginMain か main を輸出するもの) だけを選ぶ。</summary>
    public static IEnumerable<string> EnumerateVst2Candidates(string directory)
    {
        var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, MatchCasing = MatchCasing.CaseInsensitive };
        foreach (var file in Directory.EnumerateFiles(directory, "*.dll", options))
        {
            // LV2 のバンドルの中の DLL は、LV2 として出す (VST2 の入口も持つ DLL を、二重に出さない)
            if (PeInfo.GetBitness(file) != 0 && PeInfo.ExportsAny(file, "VSTPluginMain", "main") && !IsInsideLv2Bundle(file)) yield return file;
        }
    }

    /// <summary>キャッシュにある結果だけで一覧を作る (読み込まない)。</summary>
    public ScanResult FromCache() => WithDx(ToResult(_cache.Values.Where(s => File.Exists(s.Path) || Directory.Exists(s.Path))));

    /// <summary>フォルダを調べ、新しいファイル・更新されたファイルだけを別プロセスで読み込む。</summary>
    public async Task<ScanResult> ScanAsync(IProgress<string>? progress = null, CancellationToken cancellation = default)
    {
        var modules = SearchPaths().SelectMany(p => Vst3PluginScanner.EnumerateIn(p))
            .Select(m => (m.Path, m.Name))
            .Concat(Vst2SearchPaths().SelectMany(EnumerateVst2Candidates).Select(p => (Path: p, Name: System.IO.Path.GetFileNameWithoutExtension(p))))
            .Concat(ClapSearchPaths().SelectMany(EnumerateClapCandidates).Select(p => (Path: p, Name: System.IO.Path.GetFileNameWithoutExtension(p))))
            .Concat(Lv2SearchPaths().SelectMany(EnumerateLv2Bundles).Select(p => (Path: p, Name: System.IO.Path.GetFileNameWithoutExtension(p))))
            .DistinctBy(m => m.Path, StringComparer.OrdinalIgnoreCase).ToList();

        var results = new List<PluginFileScan>(modules.Count);
        var done = 0;
        using var gate = new SemaphoreSlim(Math.Max(1, Math.Min(4, Environment.ProcessorCount / 2)));
        var tasks = modules.Select(async module =>
        {
            await gate.WaitAsync(cancellation);
            try
            {
                var scan = await ScanFileAsync(module.Path, cancellation);
                lock (results) results.Add(scan);
                progress?.Report($"{Interlocked.Increment(ref done)} / {modules.Count}: {module.Name}");
            }
            finally
            {
                gate.Release();
            }
        }).ToList();
        await Task.WhenAll(tasks);

        _cache = results.ToDictionary(r => r.Path, StringComparer.OrdinalIgnoreCase);
        SaveCache();
        return WithDx(ToResult(results));
    }

    /// <summary>DirectX プラグインの一覧を、結果に混ぜる。</summary>
    static ScanResult WithDx(ScanResult result)
    {
        var (plugins, failures) = EnumerateDxPlugins();
        if (plugins.Count == 0 && failures.Count == 0) return result;
        return new ScanResult(
            [.. result.Plugins.Concat(plugins).OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase)],
            [.. result.Failures, .. failures]);
    }

    /// <summary>
    /// 登録 (HKCR\CakewalkPlugIns と HKCR\MfxSoftSynths) から、DirectX プラグインを探す。DLL は読み込まない。
    /// 64bit の登録にあるものは本体の中で、32bit の登録にしかないものは、ブリッジ (x86) で動かす (ビット数は DLL のヘッダーで決める)。
    /// DLL が見つからない登録は、失敗として返す。
    /// </summary>
    public static (IReadOnlyList<PluginInfo> Plugins, IReadOnlyList<(string Path, string Error)> Failures) EnumerateDxPlugins(IDxRegistrySource? source = null)
    {
        var plugins = new List<PluginInfo>();
        var failures = new List<(string, string)>();
        IReadOnlyList<DxRegistration> registrations;
        try
        {
            registrations = source != null ? DxRegistry.Enumerate(source) : DxRegistry.Enumerate();
        }
        catch (Exception ex)
        {
            return ([], [(Strings.Scan_DxRegistry, string.Format(Strings.Scan_DxRegistryUnreadable, ex.Message))]);
        }
        foreach (var r in registrations)
        {
            if (r.Path.Length == 0 || !File.Exists(r.Path))
            {
                failures.Add((r.Path.Length > 0 ? r.Path : $"{r.Name} {r.ClassId}", Strings.Scan_DxDllMissing));
                continue;
            }
            var bitness = PeInfo.GetBitness(r.Path);
            if (bitness == 0) bitness = r.Is64BitView ? 64 : 32;
            // 開発元は、DLL の版の情報の会社名 (登録には書かれない。リソースを読むだけで、DLL は読み込まない)
            string vendor;
            try { vendor = System.Diagnostics.FileVersionInfo.GetVersionInfo(r.Path).CompanyName?.Trim() ?? ""; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { vendor = ""; }
            plugins.Add(new PluginInfo(r.Path, r.ClassId, r.Name, vendor, r.IsInstrument ? "DXi" : "DX",
                r.IsInstrument ? PluginKind.Instrument : PluginKind.Effect, bitness, "DX"));
        }
        return (plugins, failures);
    }

    /// <summary>
    /// 次のスキャンでもう一度試すべき失敗 (ホストがない、時間切れ、結果を読めない)。プラグイン自体の失敗はキャッシュして、毎回試さない。
    /// 結果を読めない失敗は、ホスト側の不具合のことがある (標準出力へ書くプラグインで起きた) ので、直したあとに読み直せるように再試行する。
    /// 判定は <see cref="PluginFileScan.Transient"/> の印で行う (エラーの文は表示言語で変わる)。
    /// 印のない古いキャッシュ (日本語の文だけが残っている) のために、以前の文の判定も残す。
    /// </summary>
    internal static bool IsTransient(PluginFileScan scan) =>
        scan.Error != null && (scan.Transient
            || scan.Error.StartsWith("スキャン用の実行ファイル") || scan.Error.Contains("時間がかかりすぎ") || scan.Error.StartsWith("スキャン結果を読めませんでした"));

    /// <summary>ファイルの拡張子から、プラグインの形式を決める (.dll は VST2、.clap は CLAP、.lv2 のフォルダは LV2、ほかは VST3)。</summary>
    public static string FormatOf(string path) =>
        path.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) ? "VST2"
        : path.EndsWith(".clap", StringComparison.OrdinalIgnoreCase) ? "CLAP"
        : Path.TrimEndingDirectorySeparator(path).EndsWith(".lv2", StringComparison.OrdinalIgnoreCase) ? "LV2"
        : "VST3";

    async Task<PluginFileScan> ScanFileAsync(string path, CancellationToken cancellation)
    {
        var format = FormatOf(path);
        if (format == "LV2")
        {
            // ネットワークの遅いフォルダでも画面が止まらないよう、ほかのスレッドで読む
            return await Task.Run(() =>
            {
                var newest = Lv2Ticks(path);
                return _cache.TryGetValue(path, out var known) && known.LastWriteTicks == newest ? known : ScanLv2(path, newest);
            }, cancellation);
        }
        var binary = format == "VST3" ? PeInfo.ResolveVst3Binary(path) : path;
        if (binary == null) return new PluginFileScan(path, 0, 0, [], Strings.Scan_BinaryMissing);
        var ticks = File.GetLastWriteTimeUtc(binary).Ticks;
        var bitness = PeInfo.GetBitness(binary);

        if (_cache.TryGetValue(path, out var cached) && cached.LastWriteTicks == ticks && cached.Bitness == bitness && !IsTransient(cached))
            return await ProbeEditorsAsync(cached, format, cancellation);
        if (bitness == 0) return new PluginFileScan(path, ticks, 0, [], Strings.Scan_UnsupportedArchitecture);

        var result = await _host.RunAsync(path, bitness, format, cancellation);
        return await ProbeEditorsAsync(new PluginFileScan(path, ticks, bitness, result.Classes, result.Error, result.Transient), format, cancellation);
    }

    /// <summary>
    /// VST3 のエディタの有無を、まだ確かめていなければ、クラスごとに別プロセスで確かめる (ほかの形式は、プラグインの申告で分かる)。
    /// 落ちた・時間切れのものは「不明」のまま一覧に残す。エディタが使えないだけかもしれず、音の処理は動くことがあるので、スキャンの失敗にはしない。
    /// </summary>
    async Task<PluginFileScan> ProbeEditorsAsync(PluginFileScan scan, string format, CancellationToken cancellation)
    {
        if (format != "VST3" || scan.EditorProbed || scan.Error != null) return scan;
        var classes = new List<PluginClassEntry>(scan.Classes.Count);
        var probed = true;
        foreach (var entry in scan.Classes)
        {
            var result = await _host.ProbeEditorAsync(scan.Path, entry.ClassId, scan.Bitness, cancellation);
            if (result.Error != null) AppLog.Warning("プラグイン", $"「{entry.Name}」のエディタを確かめられませんでした ({scan.Path}): {result.Error}");
            if (result.Retry) probed = false;
            classes.Add(entry with { HasEditor = result.HasEditor });
        }
        return scan with { Classes = classes, EditorProbed = probed };
    }

    static ScanResult ToResult(IEnumerable<PluginFileScan> scans)
    {
        var list = scans.ToList();
        var plugins = list.SelectMany(s => s.Classes.Select(c =>
                new PluginInfo(s.Path, c.ClassId, c.Name, c.Vendor, c.SubCategories, c.Kind, s.Bitness, FormatOf(s.Path), c.HasEditor)))
            .OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        var failures = list.Where(s => s.Error != null).Select(s => (s.Path, s.Error!)).ToList();
        return new ScanResult(plugins, failures);
    }

    void LoadCache()
    {
        try
        {
            if (!File.Exists(_cachePath)) return;
            var list = JsonSerializer.Deserialize<List<PluginFileScan>>(File.ReadAllText(_cachePath));
            if (list != null) _cache = list.ToDictionary(s => s.Path, StringComparer.OrdinalIgnoreCase);
        }
        catch
        {
            // 壊れたキャッシュは無視して、次のスキャンで作り直す
        }
    }

    void SaveCache()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_cachePath)!);
            File.WriteAllText(_cachePath, JsonSerializer.Serialize(_cache.Values.ToList(), new JsonSerializerOptions { WriteIndented = true }));
        }
        catch
        {
            // 保存できなくても動作には影響しない
        }
    }

    void LoadSearchSettings()
    {
        try
        {
            if (!File.Exists(_searchSettingsPath)) return;
            var settings = JsonSerializer.Deserialize<PluginSearchSettings>(File.ReadAllText(_searchSettingsPath));
            if (settings == null) return;
            ExtraSearchPaths.AddRange(settings.ExtraPaths ?? []);
            DisabledSearchPaths.AddRange(settings.DisabledPaths ?? []);
        }
        catch
        {
            // 壊れた設定は無視して、既定のフォルダだけを探す
        }
    }

    /// <summary>ExtraSearchPaths と DisabledSearchPaths を保存する。</summary>
    public void SaveSearchSettings()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_searchSettingsPath)!);
            var settings = new PluginSearchSettings([.. ExtraSearchPaths], [.. DisabledSearchPaths]);
            File.WriteAllText(_searchSettingsPath, JsonSerializer.Serialize(settings, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch
        {
            // 保存できなくても、今回の起動中は設定どおりに探す
        }
    }
}
