// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using Tumiki.Core.Plugins;
using Tumiki.Plugins.Scanning;

namespace Tumiki.Tests;

[Collection("Plugins")]
public class PluginScanTests
{
    static string SynthPath => TestPlugins.Path("SMu2000.Vst3");

    static string TempDirectory()
    {
        // テストの出力フォルダの中に作る (ワークスペースの外には作らない)
        var dir = Path.Combine(AppContext.BaseDirectory, "scan-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    static void RequireSynth() => _ = SynthPath; // 無ければ飛ばす

    /// <summary>S-MU2000 (と、あれば 32bit の ConvologyXT) を探すスキャン。既定の検索フォルダの外に置いた人でも見つかるようにする。</summary>
    static PluginScanService SynthScanService(string data, string? hostDirectory = null)
    {
        var service = new PluginScanService(hostDirectory, data);
        TestPlugins.AddSearchFolder(service, SynthPath);
        if (TestPlugins.Find("ConvologyXT.Vst3.32") is { } convology) TestPlugins.AddSearchFolder(service, convology);
        return service;
    }

    [Fact]
    public async Task インストール済みのVST3を別プロセスで読み込んで一覧にする()
    {
        RequireSynth();
        var data = TempDirectory();
        var service = SynthScanService(data);

        var result = await service.ScanAsync(cancellation: TestContext.Current.CancellationToken);

        Assert.Contains(result.Plugins, p => p.Name == "S-MU2000" && p.Kind == PluginKind.Instrument && p.Bitness == 64);
        Assert.Contains(result.Plugins, p => p.Name == "S-MU2000 FX" && p.Kind == PluginKind.Effect);
        Assert.True(File.Exists(Path.Combine(data, "plugincache.json")), "キャッシュが書き出されていない");
        // 32bit のプラグインも、ビット数を付けて一覧に入る
        if (TestPlugins.Find("ConvologyXT.Vst3.32") != null)
            Assert.Contains(result.Plugins, p => p.Name == "Convology XT" && p.Bitness == 32);
    }

    [Fact]
    public async Task 結果を読めなかった失敗はキャッシュにあっても読み直し_標準出力へ書くVST2も一覧に入る()
    {
        // Hyper Canvas (32bit の VST2) は、読み込み中に標準出力へプログラム名の一覧を書く。
        // 以前はそれで結果を読めず、その失敗がキャッシュに残って、再スキャンしても一覧に出なかった。
        var hyperCanvas = TestPlugins.Path("HyperCanvas.Vst2.32");
        var data = TempDirectory();
        try
        {
            var stale = new PluginFileScan(hyperCanvas, File.GetLastWriteTimeUtc(hyperCanvas).Ticks, 32, [],
                "スキャン結果を読めませんでした: Invalid leading zero before '0'.");
            File.WriteAllText(Path.Combine(data, "plugincache.json"), System.Text.Json.JsonSerializer.Serialize(new[] { stale }));

            var service = new PluginScanService(dataDirectory: data);
            TestPlugins.AddSearchFolder(service, hyperCanvas);
            var result = await service.ScanAsync(cancellation: TestContext.Current.CancellationToken);

            Assert.Contains(result.Plugins, p => p.Path.Equals(hyperCanvas, StringComparison.OrdinalIgnoreCase)
                && p.Format == "VST2" && p.Bitness == 32 && p.Kind == PluginKind.Instrument && p.Name == "Hyper Canvas");
            Assert.DoesNotContain(result.Failures, f => f.Path.Equals(hyperCanvas, StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            Directory.Delete(data, recursive: true);
        }
    }

    [Fact]
    public async Task 二回目はキャッシュを使い_ホストを起動しない()
    {
        RequireSynth();
        var data = TempDirectory();
        var first = await SynthScanService(data).ScanAsync(cancellation: TestContext.Current.CancellationToken);
        Assert.NotEmpty(first.Plugins);

        // ホストの場所を存在しないフォルダにしても、キャッシュだけで同じ結果になる
        var second = await SynthScanService(data, Path.Combine(data, "no-host"))
            .ScanAsync(cancellation: TestContext.Current.CancellationToken);

        Assert.Equal(first.Plugins.Count, second.Plugins.Count);
        Assert.Equal(first.Failures.Count, second.Failures.Count);
    }

    [Fact]
    public async Task ホストがなければ_理由を付けて失敗として返す()
    {
        RequireSynth();
        var data = TempDirectory();

        var result = await SynthScanService(data, Path.Combine(data, "no-host"))
            .ScanAsync(cancellation: TestContext.Current.CancellationToken);

        // DirectX プラグインは、ホストを使わずに登録 (レジストリ) から見つけるので、ホストがなくても一覧に出る
        Assert.DoesNotContain(result.Plugins, p => p.Format != "DX");
        var hostFailures = result.Failures.Where(f => !f.Error.Contains("DirectX")).ToList();
        Assert.NotEmpty(hostFailures);
        Assert.All(hostFailures, f => Assert.Contains("スキャン用の実行ファイル", f.Error));
    }

    static string NovaPath => TestPlugins.Path("TdrNova.Vst3");

    /// <summary>TDR Nova だけをスキャンする。キャッシュには、エディタを確かめる前の版が書いた形 (HasEditor も EditorProbed もない) で、classes を入れておく。</summary>
    static async Task<(ScanResult Result, PluginFileScan Saved)> ScanNovaWithOldCacheAsync(string data, string? hostDirectory, params string[] classIds)
    {
        var binary = PeInfo.ResolveVst3Binary(NovaPath)!;
        var classes = string.Join(",", classIds.Select((id, i) => $$"""{"ClassId":"{{id}}","Name":"キャッシュの名前 {{i}}","Vendor":"","SubCategories":"","Kind":0}"""));
        var cachePath = Path.Combine(data, "plugincache.json");
        File.WriteAllText(cachePath, $$"""
            [{"Path":{{System.Text.Json.JsonSerializer.Serialize(NovaPath)}},"LastWriteTicks":{{File.GetLastWriteTimeUtc(binary).Ticks}},"Bitness":64,"Classes":[{{classes}}],"Error":null}]
            """);
        var service = new PluginScanService(hostDirectory, data);
        var novaFolder = Path.GetDirectoryName(NovaPath)!;
        TestPlugins.AddSearchFolder(service, NovaPath);
        service.DisabledSearchPaths.AddRange(service.DefaultVst3SearchPaths().Concat(service.DefaultVst2SearchPaths()).Concat(service.DefaultClapSearchPaths())
            .Where(p => !p.Equals(novaFolder, StringComparison.OrdinalIgnoreCase)));

        var result = await service.ScanAsync(cancellation: TestContext.Current.CancellationToken);
        var saved = System.Text.Json.JsonSerializer.Deserialize<List<PluginFileScan>>(File.ReadAllText(cachePath))!
            .Single(s => s.Path.Equals(NovaPath, StringComparison.OrdinalIgnoreCase));
        return (result, saved);
    }

    static string NovaClassId()
    {
        using var module = NAudio.Vst3.Vst3Module.Load(NovaPath);
        return module.GetClasses().First(c => c.IsAudioModule).ClassId;
    }

    [Fact]
    public async Task 古いキャッシュは一覧をそのまま使い_エディタの確認だけを行い_確かめられないクラスも一覧に残る()
    {
        Assert.SkipUnless(File.Exists(NovaPath) || Directory.Exists(NovaPath), "TDR Nova がインストールされていません");
        var data = TempDirectory();
        try
        {
            // 2 つ目は、実在しないクラス (確認のプロセスが失敗する)
            var (result, saved) = await ScanNovaWithOldCacheAsync(data, null, NovaClassId(), "00000000000000000000000000000000");

            var plugins = result.Plugins.Where(p => p.Path.Equals(NovaPath, StringComparison.OrdinalIgnoreCase)).ToList();
            // 名前がキャッシュのままなので、一覧は読み直していない
            Assert.True(Assert.Single(plugins, p => p.Name == "キャッシュの名前 0").HasEditor);
            Assert.Null(Assert.Single(plugins, p => p.Name == "キャッシュの名前 1").HasEditor);
            Assert.DoesNotContain(result.Failures, f => f.Path.Equals(NovaPath, StringComparison.OrdinalIgnoreCase));
            Assert.True(saved.EditorProbed); // 不明のものがあっても、次は試し直さない
            Assert.Equal([true, null], saved.Classes.Select(c => c.HasEditor));
        }
        finally
        {
            Directory.Delete(data, recursive: true);
        }
    }

    [Fact]
    public async Task ホストがなくてエディタを確かめられなければ_一覧は残し_次のスキャンで確かめる()
    {
        Assert.SkipUnless(File.Exists(NovaPath) || Directory.Exists(NovaPath), "TDR Nova がインストールされていません");
        var data = TempDirectory();
        try
        {
            var (result, saved) = await ScanNovaWithOldCacheAsync(data, Path.Combine(data, "no-host"), "x");
            Assert.Null(Assert.Single(result.Plugins, p => p.Name == "キャッシュの名前 0").HasEditor);
            Assert.False(saved.EditorProbed);
        }
        finally
        {
            Directory.Delete(data, recursive: true);
        }
    }

    [Fact]
    public async Task キャッシュだけで一覧を作れる()
    {
        RequireSynth();
        var data = TempDirectory();
        var scanned = await SynthScanService(data).ScanAsync(cancellation: TestContext.Current.CancellationToken);

        var cached = SynthScanService(data, Path.Combine(data, "no-host")).FromCache();

        Assert.NotEmpty(cached.Plugins);
        Assert.Equal(scanned.Plugins.Count, cached.Plugins.Count);
    }

    [Fact]
    public void 追加した検索フォルダは両方の形式で探し_作り直しても残る()
    {
        var data = TempDirectory();
        try
        {
            var extra = Directory.CreateDirectory(Path.Combine(data, "extra")).FullName;
            var missing = Path.Combine(data, "missing");
            var service = new PluginScanService(dataDirectory: data);
            service.ExtraSearchPaths.Add(extra);
            service.ExtraSearchPaths.Add(missing);
            service.SaveSearchSettings();

            var reloaded = new PluginScanService(dataDirectory: data);

            Assert.Equal([extra, missing], reloaded.ExtraSearchPaths);
            Assert.Contains(extra, reloaded.SearchPaths());
            Assert.Contains(extra, reloaded.Vst2SearchPaths());
            // 存在しないフォルダは設定に残すが、探さない
            Assert.DoesNotContain(missing, reloaded.SearchPaths());

            // 外したフォルダは、追加したものでも探さない
            reloaded.DisabledSearchPaths.Add(extra.ToUpperInvariant());
            Assert.DoesNotContain(extra, reloaded.SearchPaths(), StringComparer.OrdinalIgnoreCase);
            Assert.DoesNotContain(extra, reloaded.Vst2SearchPaths(), StringComparer.OrdinalIgnoreCase);
        }
        finally
        {
            Directory.Delete(data, recursive: true);
        }
    }

    [Fact]
    public void 外した既定のフォルダは探さないが_既定の一覧には残る()
    {
        var data = TempDirectory();
        try
        {
            var service = new PluginScanService(dataDirectory: data);
            var defaults = service.DefaultVst3SearchPaths().ToList();
            Assert.SkipWhen(defaults.Count == 0, "既定の VST3 フォルダがありません");
            var target = defaults[0];
            Assert.Contains(target, service.SearchPaths());

            service.DisabledSearchPaths.Add(target);
            service.SaveSearchSettings();
            var reloaded = new PluginScanService(dataDirectory: data);

            Assert.DoesNotContain(target, reloaded.SearchPaths());
            Assert.Contains(target, reloaded.DefaultVst3SearchPaths());
        }
        finally
        {
            Directory.Delete(data, recursive: true);
        }
    }

    [Fact]
    public void CLAPの決まりの検索フォルダは_無くても既定の一覧に出るが_探さない()
    {
        var data = TempDirectory();
        try
        {
            var service = new PluginScanService(dataDirectory: data);
            var common = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonProgramFiles), "CLAP");
            var user = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Common", "CLAP");
            var defaults = service.DefaultClapSearchPaths().ToList();
            Assert.Contains(common, defaults, StringComparer.OrdinalIgnoreCase);
            Assert.Contains(user, defaults, StringComparer.OrdinalIgnoreCase);
            Assert.All(defaults, p => Assert.True(Path.IsPathFullyQualified(p), p));

            // 実際に探すのは、あるフォルダだけ
            Assert.All(service.ClapSearchPaths(), p => Assert.True(Directory.Exists(p), p));
            if (!Directory.Exists(user)) Assert.DoesNotContain(user, service.ClapSearchPaths(), StringComparer.OrdinalIgnoreCase);
        }
        finally
        {
            Directory.Delete(data, recursive: true);
        }
    }

    [Fact]
    public void LV2の決まりの検索フォルダは_無くても既定の一覧に出るが_探さない()
    {
        var data = TempDirectory();
        try
        {
            var service = new PluginScanService(dataDirectory: data);
            var user = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "LV2");
            var common = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonProgramFiles), "LV2");
            var defaults = service.DefaultLv2SearchPaths().ToList();
            Assert.Contains(user, defaults, StringComparer.OrdinalIgnoreCase);
            Assert.Contains(common, defaults, StringComparer.OrdinalIgnoreCase);
            Assert.All(defaults, p => Assert.True(Path.IsPathFullyQualified(p), p));

            // 実際に探すのは、あるフォルダだけ
            Assert.All(service.Lv2SearchPaths(), p => Assert.True(Directory.Exists(p), p));
            if (!Directory.Exists(user)) Assert.DoesNotContain(user, service.Lv2SearchPaths(), StringComparer.OrdinalIgnoreCase);
        }
        finally
        {
            Directory.Delete(data, recursive: true);
        }
    }

    [Fact]
    public void PEヘッダーからビット数を判定する()
    {
        Assert.Equal(64, PeInfo.GetBitness(Path.Combine(AppContext.BaseDirectory, "Tumiki.PluginHost.exe")));
        Assert.Equal(32, PeInfo.GetBitness(Path.Combine(AppContext.BaseDirectory, "PluginHost_x86", "Tumiki.PluginHost.exe")));
        Assert.Equal(0, PeInfo.GetBitness(Path.Combine(AppContext.BaseDirectory, "no-such-file.dll")));
        var text = Path.Combine(TempDirectory(), "not-pe.dll");
        File.WriteAllText(text, "これは PE ではありません。" + new string('x', 100));
        Assert.Equal(0, PeInfo.GetBitness(text));
    }
}
