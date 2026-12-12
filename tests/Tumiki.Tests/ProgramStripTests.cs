// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Text;
using Tumiki.Bridge;
using Tumiki.Plugins;

namespace Tumiki.Tests;

/// <summary>エディタ窓のプログラムの選択欄を出すかどうかの規則と、保存、ブリッジへの受け渡し。</summary>
public class ProgramStripTests : IDisposable
{
    readonly string _folder;

    public ProgramStripTests()
    {
        _folder = Path.Combine(AppContext.BaseDirectory, "ProgramStripTests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_folder);
    }

    public void Dispose()
    {
        if (Directory.Exists(_folder) && Path.GetFullPath(_folder).StartsWith(AppContext.BaseDirectory, StringComparison.OrdinalIgnoreCase))
            Directory.Delete(_folder, recursive: true);
    }

    [Theory]
    [InlineData("VST2", true, 10, null, true)]    // FinalMaster のような VST2 は、既定で出す
    [InlineData("VST3", true, 73, null, false)]   // TDR Nova のような VST3 は、既定で隠す
    [InlineData("VST2", true, 10, false, false)]  // 利用者の選択が優先
    [InlineData("VST3", true, 73, true, true)]
    [InlineData("VST3", false, 128, true, false)] // マルチティンバーの音色は、選んでも出さない
    [InlineData("VST2", true, 1, true, false)]    // プログラムが 1 個以下なら、選んでも出さない
    [InlineData("CLAP", true, 50, null, false)]   // CLAP のプリセット (preset-discovery) も、既定で隠す
    [InlineData("CLAP", true, 50, true, true)]
    public void 規則は_形式の既定より利用者の選択を優先し_作れないときは出さない(string format, bool arePresets, int count, bool? choice, bool expected) =>
        Assert.Equal(expected, ProgramStrip.ShouldShow(format, arePresets, count, choice));

    [Fact]
    public void プラグインごとに覚え_選んでいないものはnullになる()
    {
        var store = new ProgramStripStore(_folder);
        Assert.Null(store.Get("VST3|a.vst3|A"));

        store.Set("VST3|a.vst3|A", true);
        store.Set("VST2|b.dll|B", false);

        // 別のインスタンス (アプリの再起動) でも読める
        var reloaded = new ProgramStripStore(_folder);
        Assert.True(reloaded.Get("VST3|a.vst3|A"));
        Assert.False(reloaded.Get("VST2|b.dll|B"));
        Assert.Null(reloaded.Get("VST3|c.vst3|C"));
    }

    [Fact]
    public void 壊れた設定ファイルは選んでいないものとして扱う()
    {
        File.WriteAllText(Path.Combine(_folder, "programstrip.json"), "{ これはJSONではない");
        var store = new ProgramStripStore(_folder);
        Assert.Null(store.Get("VST3|a.vst3|A"));
        store.Set("VST3|a.vst3|A", false); // 壊れていても、上書きして保存できる
        Assert.False(new ProgramStripStore(_folder).Get("VST3|a.vst3|A"));
    }

    [Fact]
    public void ブリッジの要求は_選択欄の指定が無い古い形でも読める()
    {
        var old = BridgeJson.Read<OpenEditorRequest>(Encoding.UTF8.GetBytes("""{"ownerWindow":1234,"scaleMode":"system"}"""));
        Assert.Equal("system", old.ScaleMode);
        Assert.Null(old.ShowPrograms);

        var round = BridgeJson.Read<OpenEditorRequest>(BridgeJson.Write(new OpenEditorRequest(5, null, false)));
        Assert.False(round.ShowPrograms);
    }
}
