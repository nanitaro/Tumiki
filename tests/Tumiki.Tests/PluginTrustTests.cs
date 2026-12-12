// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Text.Json.Nodes;
using Tumiki.Core.Plugins;
using Tumiki.Plugins;

namespace Tumiki.Tests;

/// <summary>
/// プロジェクトに書かれたプラグインのうち、スキャンで見つけたものと、利用者が許可したものだけを読み込むこと。
/// プラグインの読み込みの入口 (静的) を差し替えるので、実プラグインのテストと同時に動かさない。
/// </summary>
[Collection("Plugins")]
public sealed class PluginTrustTests : IDisposable
{
    static string Gain64Path => TestPlugins.Path("BitShiftGain.Vst2");

    readonly string _folder;
    readonly PluginTrust _savedTrust = PluginNodes.Trust;
    readonly PluginBlockStore _savedBlocks = PluginNodes.Blocks;
    readonly PluginLoadGuard _savedGuard = PluginNodes.Guard;

    public PluginTrustTests()
    {
        _folder = Path.Combine(AppContext.BaseDirectory, "PluginTrustTests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_folder);
        PluginNodes.Blocks = new PluginBlockStore(Path.Combine(_folder, "pluginblock.json"));
        PluginNodes.Guard = new PluginLoadGuard(_folder, pid: 1);
    }

    public void Dispose()
    {
        PluginNodes.Trust = _savedTrust;
        PluginNodes.Blocks = _savedBlocks;
        PluginNodes.Guard = _savedGuard;
        if (Directory.Exists(_folder) && Path.GetFullPath(_folder).StartsWith(AppContext.BaseDirectory, StringComparison.OrdinalIgnoreCase))
            Directory.Delete(_folder, recursive: true);
    }

    string TrustFile => Path.Combine(_folder, "plugintrust.json");

    static JsonObject Settings(string path, string classId = "") =>
        new() { ["path"] = path, ["classId"] = classId, ["name"] = "テスト", ["instrument"] = false, ["midiIn"] = false };

    static PluginInfo Info(string path, string format, string classId = "") =>
        new(path, classId, "テスト", "", "", PluginKind.Effect, 64, format);

    [Theory]
    [InlineData(@"\\127.0.0.1\share\evil.dll")]
    [InlineData(@"evil.dll")]
    [InlineData(@"C:\Users\Public\Downloads\evil.dll")]
    public void スキャンで見つけていないプラグインは_読み込まず_ポートだけのノードになる(string path)
    {
        PluginNodes.Trust = new PluginTrust(TrustFile);

        using var node = PluginNodes.Create("VST2", Settings(path));

        var blocked = Assert.IsType<BlockedPluginNode>(node);
        Assert.Equal(PluginBlockReason.Unverified, blocked.Reason);
        Assert.Equal(PluginNodes.KeyOf("VST2", Settings(path)), blocked.Key);
        Assert.NotEmpty(blocked.Ports); // つなぎ先が残る
        Assert.False(Directory.Exists(Path.Combine(_folder, "loading"))); // 読み込もうとしていない
    }

    [Fact]
    public void 判定はパスの文字列だけで行い_形式とDXのCLSIDも比べる()
    {
        var trust = new PluginTrust(TrustFile);
        trust.SetKnown([Info(@"C:\VST\a.dll", "VST2"), Info(@"C:\DX\b.dll", "DX", "{11111111-1111-1111-1111-111111111111}")]);

        Assert.True(trust.IsTrusted("VST2", Settings(@"c:\vst\A.DLL"))); // 大文字小文字は区別しない
        Assert.True(trust.IsTrusted("VST2", Settings(@"C:\VST\a.dll", "別のクラス ID"))); // VST2 などは、ファイルだけで比べる
        Assert.False(trust.IsTrusted("CLAP", Settings(@"C:\VST\a.dll"))); // 形式が違えば、別のもの
        Assert.True(trust.IsTrusted("DX", Settings(@"C:\DX\b.dll", "{11111111-1111-1111-1111-111111111111}")));
        Assert.False(trust.IsTrusted("DX", Settings(@"C:\DX\b.dll", "{22222222-2222-2222-2222-222222222222}"))); // DX は CLSID まで
        Assert.False(trust.IsTrusted("DX", Settings("", "{11111111-1111-1111-1111-111111111111}"))); // パスなしの CLSID だけでは作らない

        // スキャンし直して一覧から消えたものは、読み込まない
        trust.SetKnown([]);
        Assert.False(trust.IsTrusted("VST2", Settings(@"C:\VST\a.dll")));
    }

    [Fact]
    public void 許可すると保存され_読み戻しても許可のまま()
    {
        var trust = new PluginTrust(TrustFile);
        var settings = Settings(@"D:\外\x.vst3", "c1");
        Assert.False(trust.IsTrusted("VST3", settings));

        trust.Allow(PluginNodes.KeyOf("VST3", settings));
        trust.Allow(PluginNodes.KeyOf("VST3", settings)); // 二重に足さない

        var reloaded = new PluginTrust(TrustFile);
        Assert.True(reloaded.IsTrusted("VST3", settings));
        Assert.False(reloaded.IsTrusted("VST3", Settings(@"D:\外\x.vst3", "c2"))); // 許可はクラス ID まで
        Assert.Single(JsonNode.Parse(File.ReadAllText(TrustFile))!["allowed"]!.AsArray());
        Assert.Empty(Directory.GetFiles(_folder, "*.tmp"));
    }

    [Fact]
    public void 壊れた保存ファイルでも_空から始める()
    {
        File.WriteAllText(TrustFile, "{ not json");
        var trust = new PluginTrust(TrustFile);
        Assert.False(trust.IsTrusted("VST2", Settings(@"C:\a.dll")));
        trust.Allow("VST2|C:\\a.dll|");
        Assert.True(new PluginTrust(TrustFile).IsTrusted("VST2", Settings(@"C:\a.dll")));
    }

    [Fact]
    public void スキャンで見つけたものと_許可したものは_読み込む()
    {
        Assert.SkipUnless(File.Exists(Gain64Path), "BitShiftGain64 がインストールされていません");
        var settings = Settings(Gain64Path);

        PluginNodes.Trust = new PluginTrust(TrustFile);
        using (var blocked = PluginNodes.Create("VST2", settings)) Assert.IsType<BlockedPluginNode>(blocked);

        // スキャンで見つけた
        PluginNodes.Trust.SetKnown([Info(Gain64Path, "VST2")]);
        using (var known = PluginNodes.Create("VST2", settings)) Assert.True(Assert.IsAssignableFrom<IPluginNode>(known).IsLoaded);

        // 一覧にはないが、利用者が許可した
        PluginNodes.Trust = new PluginTrust(TrustFile);
        PluginNodes.Trust.Allow(PluginNodes.KeyOf("VST2", settings));
        using (var allowed = PluginNodes.Create("VST2", settings)) Assert.True(Assert.IsAssignableFrom<IPluginNode>(allowed).IsLoaded);
    }

    [Fact]
    public void 確かめていないプラグインは_別プロセスの指定でもブリッジを起動しない()
    {
        PluginNodes.Trust = new PluginTrust(TrustFile);
        var settings = Settings(@"\\127.0.0.1\share\evil.dll");
        settings["bridge"] = true;

        using var node = PluginNodes.Create("VST2", settings);

        Assert.IsType<BlockedPluginNode>(node);
    }
}
