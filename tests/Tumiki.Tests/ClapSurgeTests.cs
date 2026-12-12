// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using Tumiki.Audio.Engine;
using Tumiki.Audio.Nodes;
using Tumiki.Clap;
using Tumiki.Clap.Interop;
using Tumiki.Core.Graph;
using Tumiki.Core.Plugins;
using Tumiki.Plugins;
using Tumiki.Plugins.Control;

namespace Tumiki.Tests;

/// <summary>
/// Surge XT の CLAP 版を使うテスト。preset-discovery と preset-load を実物で確かめる (S-MU2000.clap はどちらも持たない)。
/// 入っていない環境では飛ばす。パッチのデータ (工場出荷のパッチ) が入っていなければ、プリセットが 0 個になるので、プリセットのテストは飛ばす。
/// </summary>
[Collection("Plugins")]
public class ClapSurgeTests(ITestOutputHelper output)
{
    // 置き場所は日本語を含まないパスにしておく。日本語のパスの確認 (Surge XT が ANSI のパスで開く件) は、日本語のフォルダへ写すテストで行う
    static string SynthPath => TestPlugins.Path("SurgeXT.Clap");
    const int Block = 512;

    static bool Installed => File.Exists(SynthPath);

    static JsonObject Settings()
    {
        string id;
        using (var module = ClapModule.Acquire(SynthPath)) id = module.GetDescriptors().First(d => d.IsInstrument).Id;
        return PluginNodes.CreateSettings(new PluginInfo(SynthPath, id, "Surge XT", "Surge Synth Team", "instrument", PluginKind.Instrument, 64, "CLAP"));
    }

    static string PluginId => Settings()["classId"]!.GetValue<string>();

    static ProcessContext ContextFor(ClapNode node)
    {
        int Count(PortKind kind, PortDirection direction) => node.Ports.Count(p => p.Kind == kind && p.Direction == direction);
        return new ProcessContext(Count(PortKind.Audio, PortDirection.Input), Count(PortKind.Audio, PortDirection.Output),
            Count(PortKind.Midi, PortDirection.Input), Count(PortKind.Midi, PortDirection.Output), Block) { Frames = Block, SampleRate = 48000 };
    }

    /// <summary>ノートを鳴らして、出力 (左) のピークとゼロ交差の数を返す。前の音は、先に止めて消しておく。</summary>
    static (float Peak, int ZeroCrossings) Play(ClapNode node, ProcessContext ctx, byte note = 60)
    {
        ctx.MidiInputs[0].Add(new MidiMessage(0, 0xB0, 123, 0));
        for (int b = 0; b < 100; b++) { node.Process(ctx); foreach (var m in ctx.MidiInputs) m.Clear(); }
        ctx.MidiInputs[0].Add(new MidiMessage(0, 0x90, note, 110));
        float peak = 0; int zc = 0; float prev = 0;
        for (int b = 0; b < 60; b++)
        {
            node.Process(ctx);
            foreach (var m in ctx.MidiInputs) m.Clear();
            foreach (var v in ctx.AudioOutputs[0].AsSpan(0, Block))
            {
                peak = Math.Max(peak, Math.Abs(v));
                if ((prev < 0) != (v < 0)) zc++;
                prev = v;
            }
        }
        ctx.MidiInputs[0].Add(new MidiMessage(0, 0x80, note, 0));
        node.Process(ctx);
        foreach (var m in ctx.MidiInputs) m.Clear();
        return (peak, zc);
    }

    async Task<ClapNode> CreateWithPresetsAsync(int atLeast)
    {
        NodeFactoryContext.SampleRate = 48000;
        var node = new ClapNode(Settings());
        Assert.Null(node.Error);
        await node.PresetIndexing.WaitAsync(TimeSpan.FromSeconds(60), TestContext.Current.CancellationToken);
        if (node.Presets.Count < atLeast)
        {
            node.Dispose();
            Assert.Skip($"Surge XT のプリセットが {atLeast} 個未満です (パッチのデータが入っていない可能性があります)");
        }
        node.Prepare(new EngineFormat(48000, Block));
        return node;
    }

    [Fact]
    public void Surge_XTでも音が出て_状態を保存して戻せる()
    {
        Assert.SkipUnless(Installed, "Surge XT (CLAP) がありません");
        NodeFactoryContext.SampleRate = 48000;
        var settings = Settings();
        using (var node = new ClapNode(settings))
        {
            Assert.Null(node.Error);
            Assert.True(node.IsInstrument);
            node.Prepare(new EngineFormat(48000, Block));
            Assert.True(Play(node, ContextFor(node)).Peak > 0.001f, "ノートオンで音が出ない");
            node.CaptureState(settings);
        }
        using var restored = new ClapNode(settings);
        Assert.Null(restored.Error);
        Assert.Null(restored.StateWarning);
    }

    [Fact]
    public void preset_discoveryで一覧ができる()
    {
        Assert.SkipUnless(Installed, "Surge XT (CLAP) がありません");
        using var module = ClapModule.Acquire(SynthPath);
        var clock = Stopwatch.StartNew();
        var result = ClapPresetDiscovery.Index(module, PluginId, TestContext.Current.CancellationToken);
        output.WriteLine($"{result.Presets.Count} 個、{clock.ElapsedMilliseconds} ms、失敗 {result.Errors.Count} 件、打ち切り {result.Truncated}");
        foreach (var e in result.Errors.Take(5)) output.WriteLine($"失敗: {e}");
        foreach (var p in result.Presets.Take(5)) output.WriteLine($"{p.Name} | {p.LocationKind} | {p.Location} | {p.LoadKey} | {p.Flags}");

        Assert.SkipWhen(result.Presets.Count == 0, "Surge XT のプリセットが見つかりません (パッチのデータが入っていない可能性があります)");
        Assert.False(result.Truncated);
        Assert.All(result.Presets, p => Assert.False(string.IsNullOrWhiteSpace(p.Name)));
        Assert.All(result.Presets.Where(p => p.LocationKind == ClapConstants.PresetLocationFile), p => Assert.True(File.Exists(p.Location), p.Location));
    }

    [Fact]
    public async Task プリセットがプログラムとして出て_選ぶと音色が変わる()
    {
        Assert.SkipUnless(Installed, "Surge XT (CLAP) がありません");
        using var node = await CreateWithPresetsAsync(atLeast: 2);
        var ctx = ContextFor(node);

        Assert.Equal(node.Presets.Count, node.GetProgramNames().Count);
        Assert.Equal(node.Presets.Count, node.ProgramCount(0));
        Assert.Equal(-1, node.CurrentProgram(0));

        // 音のはっきり違う 2 つを選ぶ (ベースとリード。ゆっくり立ち上がるパッドなどは、短い試しでは鳴らない)
        int Find(string folder) => node.Presets.Presets.ToList().FindIndex(p => p.Location?.Contains($@"\{folder}\", StringComparison.OrdinalIgnoreCase) == true);
        var first = Find("Basses");
        var second = Find("Leads");
        Assert.True(first >= 0 && second >= 0, "ベースとリードのプリセットが見つからない");

        // Surge XT は、読み込みを次の処理で行い (preset-load を受けた時点では、まだ変わっていない)、2 つ目からは、
        // main-thread の呼び出し (on_main_thread) を受けるまで音を止める。アプリでは画面スレッドが自動で呼ぶが、
        // 画面スレッドのないテストでは、ノードの main-thread の操作 (GetParameterValues) のときに呼ばせる
        (byte[]? State, (float Peak, int ZeroCrossings) Sound) LoadAndPlay(int index)
        {
            node.SelectProgram(index);
            Assert.Equal(index, node.CurrentProgram(0));
            Play(node, ctx);
            node.GetParameterValues();
            var sound = Play(node, ctx);
            return (node.SaveState(), sound);
        }

        var (stateA, a) = LoadAndPlay(first);
        var (stateB, b) = LoadAndPlay(second);

        output.WriteLine($"{node.GetProgramNames()[first]}: ピーク {a.Peak:0.000} / ゼロ交差 {a.ZeroCrossings}");
        output.WriteLine($"{node.GetProgramNames()[second]}: ピーク {b.Peak:0.000} / ゼロ交差 {b.ZeroCrossings}");
        Assert.NotNull(stateA);
        Assert.False(stateA.AsSpan().SequenceEqual(stateB), "プリセットを選んでも、状態が変わらない");
        Assert.True(a != b, "プリセットを選んでも、音が変わらない");

        // 一覧にない番号は無視する
        node.SelectProgram(node.Presets.Count + 10);
        Assert.Equal(second, node.CurrentProgram(0));
    }

    [Fact]
    public async Task プログラムチェンジでプリセットが読み込まれる()
    {
        Assert.SkipUnless(Installed, "Surge XT (CLAP) がありません");
        using var node = await CreateWithPresetsAsync(atLeast: 6);
        node.TryApplySettings(WithMode(node, ProgramChangeMode.SetProgram));
        var ctx = ContextFor(node);

        ctx.MidiInputs[0].Add(new MidiMessage(0, 0xC0, 5, 0));
        node.Process(ctx);
        ctx.MidiInputs[0].Clear();

        // 読み込みは、オーディオスレッドの外 (作業用のスレッド) で行うので、番号が変わるまで待つ
        var clock = Stopwatch.StartNew();
        while (node.CurrentProgram(0) != 5 && clock.Elapsed < TimeSpan.FromSeconds(10))
        {
            await Task.Delay(20, TestContext.Current.CancellationToken);
            node.Process(ctx);
        }
        Assert.Equal(5, node.CurrentProgram(0));
        Assert.Contains("CLAP のプリセット", node.ProgramSource(0));
    }

    static JsonObject WithMode(ClapNode node, ProgramChangeMode mode)
    {
        var settings = Settings();
        var program = ProgramChangeSettings.From(settings) with { Mode = mode };
        program.WriteTo(settings);
        return settings;
    }

    [Fact]
    public async Task 一覧を作っている途中で捨てても_落ちずにDLLを手放す()
    {
        Assert.SkipUnless(Installed, "Surge XT (CLAP) がありません");
        NodeFactoryContext.SampleRate = 48000;
        var before = ClapModule.LoadedCount;
        var node = new ClapNode(Settings());
        var indexing = node.PresetIndexing;
        node.Dispose();
        await indexing.WaitAsync(TimeSpan.FromSeconds(60), TestContext.Current.CancellationToken);
        Assert.Equal(before, ClapModule.LoadedCount);
    }

    /// <summary>
    /// パスに日本語を含むフォルダに置いた Surge XT でも、プリセットが読めること (回帰)。
    /// Surge XT は、UTF-8 のパスを開けず、ANSI のパスで開く。日本語のない場所に置くと見えなくなるので、
    /// 日本語のフォルダへ写して確かめる。テストの出力先の下の専用フォルダに作り、終わったら消す。
    /// </summary>
    [Fact]
    public async Task 日本語のフォルダに置いても_プリセットが読める()
    {
        Assert.SkipUnless(Installed, "Surge XT (CLAP) がありません");
        const string folder = "エフェクト類";
        Assert.SkipUnless(Marshal.PtrToStringAnsi(Marshal.StringToHGlobalAnsi(folder)) == folder, "この環境の ANSI のコードページでは、日本語のパスを表せません");

        var root = Path.Combine(AppContext.BaseDirectory, "ClapSurgeTests", Guid.NewGuid().ToString("N"), folder, "surge-xt");
        try
        {
            Directory.CreateDirectory(Path.Combine(root, "SurgeXTData"));
            var clap = Path.Combine(root, "Surge XT.clap");
            File.Copy(SynthPath, clap);
            // 全部は写さない (時間がかかるため)。Basses の数個があれば、読めるかを確かめられる
            var sourceBasses = Path.Combine(Path.GetDirectoryName(SynthPath)!, "SurgeXTData", "patches_factory", "Basses");
            Assert.SkipUnless(Directory.Exists(sourceBasses), "Surge XT のパッチのデータ (Basses) がありません");
            var destBasses = Path.Combine(root, "SurgeXTData", "patches_factory", "Basses");
            Directory.CreateDirectory(destBasses);
            foreach (var file in Directory.EnumerateFiles(sourceBasses, "*.fxp").Take(5)) File.Copy(file, Path.Combine(destBasses, Path.GetFileName(file)));

            NodeFactoryContext.SampleRate = 48000;
            var settings = PluginNodes.CreateSettings(new PluginInfo(clap, PluginId, "Surge XT", "Surge Synth Team", "instrument", PluginKind.Instrument, 64, "CLAP"));
            using var node = new ClapNode(settings);
            Assert.Null(node.Error);
            await node.PresetIndexing.WaitAsync(TimeSpan.FromSeconds(60), TestContext.Current.CancellationToken);
            node.Prepare(new EngineFormat(48000, Block));

            Assert.True(node.Presets.Count >= 1, "日本語のフォルダでは、プリセットが 1 つも読めない");
            node.SelectProgram(0);
            Assert.Equal(0, node.CurrentProgram(0));
        }
        finally
        {
            Directory.Delete(Path.GetDirectoryName(Path.GetDirectoryName(root))!, recursive: true);
        }
    }
}
