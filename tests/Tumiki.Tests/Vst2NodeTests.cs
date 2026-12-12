// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Text.Json.Nodes;
using Tumiki.Audio.Engine;
using Tumiki.Audio.Nodes;
using Tumiki.Core.Graph;
using Tumiki.Core.Plugins;
using Tumiki.Plugins;
using Tumiki.Plugins.Scanning;
using Tumiki.Vst2;

namespace Tumiki.Tests;

/// <summary>実際にインストールされている VST2 プラグインを使うテスト。入っていない環境では飛ばす。</summary>
[Collection("Plugins")]
public class Vst2NodeTests
{
    static string GainPath => TestPlugins.Path("BitShiftGain.Vst2");
    static string SynthPath => TestPlugins.Path("SoundCanvasVA.Vst2");
    static string ConvologyPath => TestPlugins.Path("ConvologyXT.Vst2");
    static string Gain32Path => TestPlugins.Path("BitShiftGain.Vst2.32");

    static JsonObject Settings(string path, string name, bool instrument) => PluginNodes.CreateSettings(
        new PluginInfo(path, "0", name, "", "", instrument ? PluginKind.Instrument : PluginKind.Effect, 64, "VST2"));

    static float Peak(ProcessContext ctx) => ctx.AudioOutputs.SelectMany(b => b.Take(ctx.Frames)).Select(Math.Abs).DefaultIfEmpty(0).Max();

    [Fact]
    public void エフェクトはオーディオを通し_ポートが自動で作られる()
    {
        Assert.SkipUnless(File.Exists(GainPath), "BitShiftGain64 がインストールされていません");
        NodeFactoryContext.SampleRate = 48000;
        using var node = new Vst2Node(Settings(GainPath, "BitShiftGain", instrument: false));

        Assert.Null(node.Error);
        Assert.Equal("VST2", node.Format);
        Assert.Equal(2, node.Ports.Count(p => p.Kind == PortKind.Audio && p.Direction == PortDirection.Input));
        Assert.Equal(2, node.Ports.Count(p => p.Kind == PortKind.Audio && p.Direction == PortDirection.Output));
        // MIDI を受け取らないエフェクトでも、MIDI ラーン用に MIDI 入力を持つ。MIDI 出力は持たない
        Assert.Single(node.Ports, p => p.Kind == PortKind.Midi && p.Direction == PortDirection.Input);
        Assert.DoesNotContain(node.Ports, p => p.Kind == PortKind.Midi && p.Direction == PortDirection.Output);

        node.Prepare(new EngineFormat(48000, 256));
        var ctx = new ProcessContext(2, 2, 0, 0, 256) { Frames = 256, SampleRate = 48000 };
        float peak = 0;
        for (int b = 0; b < 20; b++)
        {
            for (int c = 0; c < 2; c++)
                for (int f = 0; f < 256; f++) ctx.AudioInputs[c][f] = 0.5f * MathF.Sin(2 * MathF.PI * 440 * (b * 256 + f) / 48000f);
            node.Process(ctx);
            peak = Math.Max(peak, Peak(ctx));
        }
        Assert.InRange(peak, 0.4f, 0.6f); // 既定のつまみの位置ではゲインは 0 dB
    }

    [Fact]
    public void エディタの有無は_プラグインの印で分かる()
    {
        Assert.SkipUnless(File.Exists(GainPath) && File.Exists(ConvologyPath), "BitShiftGain64 / ConvologyXT_64 がインストールされていません");
        NodeFactoryContext.SampleRate = 48000;
        // BitShiftGain は画面を持たない (汎用エディタだけで操作する)。ConvologyXT は画面を持つ
        using (var gain = new Vst2Node(Settings(GainPath, "BitShiftGain", instrument: false)))
            Assert.False(gain.HasEditor);
        using (var convology = new Vst2Node(Settings(ConvologyPath, "ConvologyXT", instrument: false)))
            Assert.True(convology.HasEditor);
    }

    [Fact]
    public void インストゥルメントはMIDIで鳴り_プログラムチェンジは素通しで音色が変わる()
    {
        Assert.SkipUnless(File.Exists(SynthPath), "SOUND Canvas VA がインストールされていません");
        NodeFactoryContext.SampleRate = 48000;
        using var node = new Vst2Node(Settings(SynthPath, "SOUND Canvas VA", instrument: true));
        Assert.Null(node.Error);
        Assert.Contains(node.Ports, p => p.Kind == PortKind.Midi && p.Direction == PortDirection.Input);
        Assert.DoesNotContain(node.Ports, p => p.Kind == PortKind.Audio && p.Direction == PortDirection.Input);

        node.Prepare(new EngineFormat(48000, 256));
        var ctx = new ProcessContext(0, 2, 1, 0, 256) { Frames = 256, SampleRate = 48000 };

        (float Peak, int ZeroCrossings) Play(byte status, byte d1, byte d2, int blocks)
        {
            ctx.MidiInputs[0].Clear();
            ctx.MidiInputs[0].Add(new MidiMessage(0, status, d1, d2));
            float peak = 0; int zc = 0; float prev = 0;
            for (int b = 0; b < blocks; b++)
            {
                node.Process(ctx);
                peak = Math.Max(peak, Peak(ctx));
                foreach (var v in ctx.AudioOutputs[0].Take(256)) { if ((prev < 0) != (v < 0)) zc++; prev = v; }
                ctx.MidiInputs[0].Clear();
            }
            return (peak, zc);
        }

        var before = Play(0x90, 60, 100, 40);
        Play(0x80, 60, 0, 120);
        Assert.True(before.Peak > 0.001f, "ノートオンで音が出ない");
        Play(0xC0, 48, 0, 4);
        var after = Play(0x90, 60, 100, 40);
        Assert.NotEqual(before.ZeroCrossings, after.ZeroCrossings);
    }

    [Fact]
    public void MIDIのサンプル位置が保たれる()
    {
        Assert.SkipUnless(File.Exists(SynthPath), "SOUND Canvas VA がインストールされていません");
        NodeFactoryContext.SampleRate = 48000;
        using var node = new Vst2Node(Settings(SynthPath, "SOUND Canvas VA", instrument: true));
        node.Prepare(new EngineFormat(48000, 512));
        var ctx = new ProcessContext(0, 2, 1, 0, 512) { Frames = 512, SampleRate = 48000 };

        int FirstSound(int noteOffset)
        {
            // いったん止めて、十分に静かにしてから測る
            ctx.MidiInputs[0].Clear();
            ctx.MidiInputs[0].Add(new MidiMessage(0, 0xB0, 123, 0));
            for (int b = 0; b < 120; b++) { node.Process(ctx); ctx.MidiInputs[0].Clear(); }

            ctx.MidiInputs[0].Add(new MidiMessage(noteOffset, 0x90, 60, 127));
            for (int b = 0; b < 8; b++)
            {
                node.Process(ctx);
                ctx.MidiInputs[0].Clear();
                var index = Array.FindIndex(ctx.AudioOutputs[0], 0, 512, v => Math.Abs(v) > 1e-4f);
                if (index >= 0) return b * 512 + index;
            }
            return -1;
        }

        var early = FirstSound(0);
        var late = FirstSound(300);
        Assert.True(early >= 0 && late >= 0, "音が出ない");
        Assert.InRange(late - early, 250, 350); // 発音の位置が 300 サンプル後ろにずれる
    }

    [Fact]
    public void 状態とプログラムのファイルを保存して戻せる()
    {
        Assert.SkipUnless(File.Exists(GainPath), "BitShiftGain64 がインストールされていません");
        using var plugin = Vst2Plugin.Load(GainPath);
        plugin.Setup(48000, 256);
        plugin.Resume();

        plugin.SetParameter(0, 0.9f);
        var state = plugin.SaveState();
        var programFile = plugin.SaveProgramFile();
        var bankFile = plugin.SaveBankFile();

        plugin.SetParameter(0, 0.1f);
        plugin.LoadProgramFile(programFile);
        Assert.Equal(0.9f, plugin.GetParameter(0), 0.01f);

        plugin.SetParameter(0, 0.1f);
        plugin.LoadState(state);
        Assert.Equal(0.9f, plugin.GetParameter(0), 0.01f);

        plugin.SetParameter(0, 0.1f);
        plugin.LoadBankFile(bankFile);
        Assert.Equal(0.9f, plugin.GetParameter(0), 0.01f);

        // 別のプラグインのプリセットは受け付けない
        var other = FxFile.WriteProgram(new FxProgram(0x1234, 1, "x", [0.5f], null));
        Assert.Throws<InvalidDataException>(() => plugin.LoadProgramFile(other));
    }

    [Fact]
    public void 状態はプロジェクトに保存して別のインスタンスで戻せる()
    {
        Assert.SkipUnless(File.Exists(GainPath), "BitShiftGain64 がインストールされていません");
        NodeFactoryContext.SampleRate = 48000;
        var settings = Settings(GainPath, "BitShiftGain", instrument: false);
        using (var first = new Vst2Node(settings))
        {
            first.CaptureState(settings);
        }
        Assert.False(string.IsNullOrEmpty(settings["state"]?.GetValue<string>()));
        Assert.Equal(2, settings["audioOut"]!.GetValue<int>());

        using var second = new Vst2Node(settings);

        Assert.Null(second.Error);
        Assert.Null(second.StateWarning);
    }

    [Fact]
    public void プラグインはブロックごとにホストの時間情報を要求し_受け取れる()
    {
        Assert.SkipUnless(File.Exists(ConvologyPath), "ConvologyXT_64 がインストールされていません");
        var log = new List<string>();
        using var plugin = Vst2Plugin.Load(ConvologyPath, callbackLog: s => { lock (log) log.Add(s); });
        plugin.Tempo = 90;
        plugin.Setup(48000, 256);
        plugin.Resume();
        for (int b = 0; b < 6; b++) plugin.Process(256);

        lock (log)
        {
            var timeCalls = log.Where(l => l.StartsWith("host 0x07")).ToList();
            Assert.NotEmpty(timeCalls);
            // 戻り値 (ポインタ) が 0 でないこと: "... -> <値>" の値を取り出して調べる
            Assert.All(timeCalls, l => Assert.NotEqual("0", l[(l.LastIndexOf("-> ", StringComparison.Ordinal) + 3)..].Trim()));
        }
    }

    [Fact]
    public void 読み込めない_または32bitのプラグインは_理由を付けて無音のノードになる()
    {
        NodeFactoryContext.SampleRate = 48000;
        using var missing = new Vst2Node(Settings(@"C:\no\such\Plugin.dll", "なぞ", instrument: false));
        Assert.NotNull(missing.Error);
        Assert.False(missing.IsLoaded);
        missing.Process(new ProcessContext(2, 2, 0, 0, 64) { Frames = 64, SampleRate = 48000 }); // 例外を出さない

        Assert.SkipUnless(File.Exists(Gain32Path), "BitShiftGain32 がインストールされていません");
        using var x86 = new Vst2Node(Settings(Gain32Path, "BitShiftGain32", instrument: false));
        Assert.Contains("32bit", x86.Error);
    }

    [Fact]
    public async Task スキャンでVST2が見つかり_形式と種類とビット数が付く()
    {
        Assert.SkipUnless(File.Exists(SynthPath) && File.Exists(GainPath), "VST2 のプラグインがインストールされていません");
        var data = Path.Combine(AppContext.BaseDirectory, "scan-tests", Guid.NewGuid().ToString("N"));
        var service = new PluginScanService(dataDirectory: data);
        var gain32 = TestPlugins.Find("BitShiftGain.Vst2.32");
        foreach (var path in new[] { SynthPath, GainPath, gain32 })
            if (path != null) TestPlugins.AddSearchFolder(service, path);

        var result = await service.ScanAsync(cancellation: TestContext.Current.CancellationToken);

        Assert.Contains(result.Plugins, p => p.Format == "VST2" && p.Name == "SOUND Canvas VA" && p.Kind == PluginKind.Instrument && p.Bitness == 64);
        Assert.Contains(result.Plugins, p => p.Format == "VST2" && p.Name == "BitShiftGain" && p.Kind == PluginKind.Effect && p.Bitness == 64);
        if (gain32 != null)
            Assert.Contains(result.Plugins, p => p.Format == "VST2" && p.Name == "BitShiftGain" && p.Bitness == 32);
        // 依存の DLL など、プラグインでないものは一覧に入らない
        Assert.DoesNotContain(result.Plugins, p => p.Format == "VST2" && p.Path.EndsWith("NAudio.Core.dll", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void 輸出関数の名前からVST2のDLLを見分ける()
    {
        Assert.SkipUnless(File.Exists(SynthPath), "SOUND Canvas VA がインストールされていません");
        Assert.True(PeInfo.ExportsAny(SynthPath, "VSTPluginMain", "main"));
        Assert.False(PeInfo.ExportsAny(Path.Combine(Environment.SystemDirectory, "kernel32.dll"), "VSTPluginMain", "main"));
        Assert.False(PeInfo.ExportsAny(Path.Combine(AppContext.BaseDirectory, "no-such.dll"), "main"));
    }
}
