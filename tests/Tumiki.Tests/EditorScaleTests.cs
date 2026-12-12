// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Text;
using Tumiki.Bridge;
using Tumiki.Plugins;

namespace Tumiki.Tests;

/// <summary>エディタ窓の表示スケールの値と、保存、ブリッジへの受け渡し。</summary>
public class EditorScaleTests : IDisposable
{
    readonly string _folder;

    public EditorScaleTests()
    {
        _folder = Path.Combine(AppContext.BaseDirectory, "EditorScaleTests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_folder);
    }

    public void Dispose()
    {
        if (Directory.Exists(_folder) && Path.GetFullPath(_folder).StartsWith(AppContext.BaseDirectory, StringComparison.OrdinalIgnoreCase))
            Directory.Delete(_folder, recursive: true);
    }

    [Theory]
    [InlineData(null, "auto")]
    [InlineData("", "auto")]
    [InlineData("なぞ", "auto")]
    [InlineData("AUTO", "auto")]
    [InlineData("System", "system")]
    [InlineData("1.5", "1.50")]
    [InlineData("1.50", "1.50")]
    [InlineData("2", "2.00")]
    [InlineData("1.3", "auto")] // 候補にない倍率は受け付けない
    public void 値は正規化され_知らない値は自動になる(string? input, string expected) =>
        Assert.Equal(expected, EditorScale.Normalize(input));

    [Fact]
    public void 固定の倍率は文字列と行き来できる()
    {
        foreach (var scale in EditorScale.FixedScales)
        {
            var text = EditorScale.FromFixed(scale);
            Assert.True(EditorScale.TryGetFixed(text, out var back));
            Assert.Equal(scale, back);
        }
        Assert.False(EditorScale.TryGetFixed(EditorScale.Auto, out _));
        Assert.False(EditorScale.TryGetFixed(EditorScale.System, out _));
    }

    [Fact]
    public void プラグインごとに覚え_自動に戻すとファイルから消える()
    {
        var store = new EditorScaleStore(_folder);
        Assert.Equal("auto", store.Get("VST3|a.vst3|A"));

        store.Set("VST3|a.vst3|A", "1.00");
        store.Set("VST2|b.dll|B", "system");

        // 別のインスタンス (アプリの再起動) でも読める
        var reloaded = new EditorScaleStore(_folder);
        Assert.Equal("1.00", reloaded.Get("VST3|a.vst3|A"));
        Assert.Equal("system", reloaded.Get("VST2|b.dll|B"));
        Assert.Equal("auto", reloaded.Get("VST3|c.vst3|C"));

        reloaded.Set("VST3|a.vst3|A", "auto");
        var text = File.ReadAllText(Path.Combine(_folder, "editorscale.json"));
        Assert.DoesNotContain("a.vst3", text);
        Assert.Contains("b.dll", text);
    }

    [Fact]
    public void 壊れた設定ファイルは自動として扱う()
    {
        File.WriteAllText(Path.Combine(_folder, "editorscale.json"), "{ これはJSONではない");
        var store = new EditorScaleStore(_folder);
        Assert.Equal("auto", store.Get("VST3|a.vst3|A"));
        store.Set("VST3|a.vst3|A", "1.25"); // 壊れていても、上書きして保存できる
        Assert.Equal("1.25", new EditorScaleStore(_folder).Get("VST3|a.vst3|A"));
    }

    [Fact]
    public void ブリッジの要求は_表示スケールが無い古い形でも読める()
    {
        var old = BridgeJson.Read<OpenEditorRequest>(Encoding.UTF8.GetBytes("""{"ownerWindow":1234}"""));
        Assert.Equal(1234, old.OwnerWindow);
        Assert.Null(old.ScaleMode);

        var round = BridgeJson.Read<OpenEditorRequest>(BridgeJson.Write(new OpenEditorRequest(5, "system")));
        Assert.Equal("system", round.ScaleMode);
    }
}
