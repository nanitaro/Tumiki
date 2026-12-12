// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Text.Json.Nodes;
using NAudio.Vst3;
using Tumiki.Audio.Engine;
using Tumiki.Audio.Nodes;
using Tumiki.Core.Graph;
using Tumiki.Core.Plugins;
using Tumiki.Plugins;

namespace Tumiki.Tests;

/// <summary>
/// 拡張した NAudio.Vst3 (external/NAudio) の追加機能を、実際のプラグインで確かめる。入っていない環境では飛ばす。
/// 手元には MIDI 出力を持つプラグインや MIDI エフェクトがないため、その部分はここでは確かめていない。
/// </summary>
[Collection("Plugins")]
public class Vst3ForkTests
{
    static string SynthPath => TestPlugins.Path("SMu2000.Vst3");
    static string NovaPath => TestPlugins.Path("TdrNova.Vst3");
    static string ElementPath => TestPlugins.Path("KvElementFx.Vst3");

    static bool Installed(string path) => Directory.Exists(path) || File.Exists(path);

    static Vst3Plugin Create(Vst3Module module, string className, Vst3PluginOptions? options = null)
    {
        var info = module.GetClasses().First(c => c.IsAudioModule && c.Name == className);
        return module.CreatePlugin(info, 48000, 512, options ?? new Vst3PluginOptions { Realtime = true, AllowAnyChannelCount = true });
    }

    static JsonObject Settings(string path, string name, bool instrument) => PluginNodes.CreateSettings(
        new PluginInfo(path, "", name, "", "", instrument ? PluginKind.Instrument : PluginKind.Effect, 64));

    [Fact]
    public void プラグインが答えるチャンネルとユニットの対応から_チャンネルごとのプログラム用パラメータが決まる()
    {
        Assert.SkipUnless(Installed(SynthPath), "S-MU2000 がありません");
        using var module = Vst3Module.Load(SynthPath);
        using var plugin = Create(module, "S-MU2000");

        Assert.Equal(1, plugin.UnitIdForChannel(0));
        Assert.Equal(16, plugin.UnitIdForChannel(15));
        Assert.Equal("Ch1 Program", plugin.ProgramChangeParameterForChannel(0)?.Title);
        Assert.Equal("Ch2 Program", plugin.ProgramChangeParameterForChannel(1)?.Title);
        Assert.Equal("Ch16 Program", plugin.ProgramChangeParameterForChannel(15)?.Title);
    }

    [Fact]
    public void ユニットの対応を答えないプラグインでは_チャンネルのユニットは不明になる()
    {
        Assert.SkipUnless(Installed(NovaPath), "TDR Nova がありません");
        using var module = Vst3Module.Load(NovaPath);
        using var plugin = Create(module, "TDR Nova");

        Assert.Equal(-1, plugin.UnitIdForChannel(0));
        Assert.Null(plugin.ProgramChangeParameterForChannel(0));
    }

    [Fact]
    public void バスの構成が読め_サイドチェインは補助のバスとして出る()
    {
        Assert.SkipUnless(Installed(NovaPath), "TDR Nova がありません");
        using var module = Vst3Module.Load(NovaPath);
        using var plugin = Create(module, "TDR Nova");

        Assert.Equal(2, plugin.InputBuses.Count);
        Assert.False(plugin.InputBuses[0].IsAux);
        Assert.Equal(2, plugin.InputBuses[0].ChannelCount);
        Assert.True(plugin.InputBuses[1].IsAux);
        Assert.Equal(1, plugin.InputBuses[1].ChannelCount);
        Assert.Contains("Sidechain", plugin.InputBuses[1].Name);
        Assert.True(plugin.IsBusActive(input: true, 0));
        Assert.False(plugin.IsBusActive(input: true, 1));       // 補助のバスは、最初は無効
    }

    [Fact]
    public void 補助のバスを切り替えても_処理は続けられ_有効な間はサイドチェインの音を渡せる()
    {
        Assert.SkipUnless(Installed(NovaPath), "TDR Nova がありません");
        using var module = Vst3Module.Load(NovaPath);
        using var plugin = Create(module, "TDR Nova");

        void Run(int blocks)
        {
            for (int b = 0; b < blocks; b++)
            {
                for (int c = 0; c < 2; c++)
                    for (int f = 0; f < 256; f++) plugin.GetInputChannel(0, c)[f] = 0.5f * MathF.Sin(2 * MathF.PI * 440 * (b * 256 + f) / 48000f);
                if (plugin.IsBusActive(true, 1))
                    for (int f = 0; f < 256; f++) plugin.GetInputChannel(1, 0)[f] = 0.5f;
                plugin.ProcessPlanar(256);
            }
        }

        Run(20);
        plugin.SetBusActive(input: true, 1, active: true);
        Assert.True(plugin.IsBusActive(true, 1));
        Run(20);
        plugin.SetBusActive(input: true, 1, active: false);
        Assert.False(plugin.IsBusActive(true, 1));
        Run(20);

        var peak = Enumerable.Range(0, 256).Max(f => Math.Abs(plugin.GetOutputChannel(0, 0)[f]));
        Assert.InRange(peak, 0.05f, 1.5f); // 切り替えたあとも、音は出続けている
    }

    [Fact]
    public void プラナーの処理は_インターリーブの処理と同じ結果になる()
    {
        Assert.SkipUnless(Installed(NovaPath), "TDR Nova がありません");
        using var module = Vst3Module.Load(NovaPath);
        using var interleaved = Create(module, "TDR Nova");
        using var planar = Create(module, "TDR Nova");
        const int frames = 256;
        var input = new float[frames * 2];
        var output = new float[frames * 2];

        for (int block = 0; block < 12; block++)
        {
            for (int f = 0; f < frames; f++)
            {
                var v = 0.4f * MathF.Sin(2 * MathF.PI * 330 * (block * frames + f) / 48000f);
                input[f * 2] = v;
                input[f * 2 + 1] = v * 0.5f;
                planar.GetInputChannel(0, 0)[f] = v;
                planar.GetInputChannel(0, 1)[f] = v * 0.5f;
            }
            interleaved.Process(input, output, frames);
            planar.ProcessPlanar(frames);
        }

        for (int f = 0; f < frames; f++)
        {
            Assert.Equal(output[f * 2], planar.GetOutputChannel(0, 0)[f], 1e-6);
            Assert.Equal(output[f * 2 + 1], planar.GetOutputChannel(0, 1)[f], 1e-6);
        }
    }

    [Fact]
    public void ノードは_サイドチェインのポートに接続がつながったときだけバスを有効にする()
    {
        Assert.SkipUnless(Installed(NovaPath), "TDR Nova がありません");
        NodeFactoryContext.SampleRate = 48000;
        using var node = new Vst3Node(Settings(NovaPath, "TDR Nova", instrument: false));
        Assert.Null(node.Error);
        Assert.False(node.IsBusActive(true, 1));

        node.OnConnectionsChanged(new HashSet<string> { "in1_1" }, new HashSet<string>());
        Assert.True(node.IsBusActive(true, 1));

        node.OnConnectionsChanged(new HashSet<string> { "in1" }, new HashSet<string>());
        Assert.False(node.IsBusActive(true, 1));
    }

    [Fact]
    public void ブロックの中のサンプル位置が保たれる()
    {
        Assert.SkipUnless(Installed(SynthPath), "S-MU2000 がありません");
        NodeFactoryContext.SampleRate = 48000;
        using var node = new Vst3Node(Settings(SynthPath, "S-MU2000", instrument: true));
        node.Prepare(new EngineFormat(48000, 512));
        var audioIn = node.Ports.Count(p => p.Kind == PortKind.Audio && p.Direction == PortDirection.Input);
        var ctx = new ProcessContext(audioIn, 2, 1, 0, 512) { Frames = 512, SampleRate = 48000 };

        int FirstSound(int noteOffset)
        {
            ctx.MidiInputs[0].Clear();
            ctx.MidiInputs[0].Add(new MidiMessage(0, 0xB0, 120, 0));
            for (int b = 0; b < 200; b++) { node.Process(ctx); ctx.MidiInputs[0].Clear(); }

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
        Assert.InRange(late - early, 250, 350);                 // 発音の位置が 300 サンプル後ろにずれる
    }

    [Fact]
    public void ポリフォニックプレッシャーとチャンネル指定のCCは_例外なく渡せる()
    {
        Assert.SkipUnless(Installed(SynthPath), "S-MU2000 がありません");
        using var module = Vst3Module.Load(SynthPath);
        using var plugin = Create(module, "S-MU2000");
        Assert.True(plugin.AcceptsEvents);
        Assert.True(plugin.SupportsMidiController(0, 1));        // モジュレーションホイールはチャンネル 1 にも 10 にも割り当て
        Assert.True(plugin.SupportsMidiController(9, 1));

        plugin.EnqueueNoteOn(60, 0.8f, 0, 10);
        plugin.EnqueuePolyPressure(60, 0.5f, 0, 20);
        Assert.True(plugin.EnqueueControlChange(9, 1, 0.5, 30));
        Assert.True(plugin.EnqueuePitchBend(2, 0.75, 40));
        plugin.EnqueueNoteOff(60, 0f, 0, 400);

        var silence = new float[512 * 2];
        plugin.Process(silence, new float[512 * 2], 512);         // 例外を出さずに処理できる
        Assert.Empty(plugin.OutputMidiEvents.ToArray());          // このプラグインは MIDI を出さない
    }

    [Fact]
    public void 多数のバスを持つプラグインも_ポートが上限の中で作られ_処理できる()
    {
        Assert.SkipUnless(Installed(ElementPath), "KV-Element-FX がありません");
        NodeFactoryContext.SampleRate = 48000;
        using var node = new Vst3Node(Settings(ElementPath, "Element FX", instrument: false));
        Assert.Null(node.Error);

        var audioIn = node.Ports.Count(p => p.Kind == PortKind.Audio && p.Direction == PortDirection.Input);
        var audioOut = node.Ports.Count(p => p.Kind == PortKind.Audio && p.Direction == PortDirection.Output);
        Assert.Equal(32, audioIn);                                // 17 バス × 2ch = 34 のうち、先頭の 32
        Assert.Equal(32, audioOut);
        Assert.Contains(node.Ports, p => p.Id == "in1" && p.Name == "1");
        Assert.Contains(node.Ports, p => p.Id == "in1_1" && p.Name.StartsWith("Aux 1"));

        node.Prepare(new EngineFormat(48000, 256));
        var ctx = new ProcessContext(audioIn, audioOut, 1, 0, 256) { Frames = 256, SampleRate = 48000 };
        node.Process(ctx);                                        // 補助のバスが無効のままでも、例外なく処理できる
    }
}
