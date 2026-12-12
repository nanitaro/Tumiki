// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Text.Json.Nodes;
using Tumiki.Audio.Engine;
using Tumiki.Audio.Nodes;
using Tumiki.Core.Graph;
using Tumiki.Core.Plugins;
using Tumiki.Plugins;

namespace Tumiki.Tests;

/// <summary>実際にインストールされているプラグインを使うテスト。入っていない環境では飛ばす。</summary>
[Collection("Plugins")]
public class Vst3NodeTests
{
    static string NovaPath => TestPlugins.Path("TdrNova.Vst3");
    static string SynthPath => TestPlugins.Path("SMu2000.Vst3");

    static JsonObject Settings(string path, string name, bool instrument) => PluginNodes.CreateSettings(
        new PluginInfo(path, "", name, "", "", instrument ? PluginKind.Instrument : PluginKind.Effect, 64));

    static bool Installed(string path) => Directory.Exists(path) || File.Exists(path);

    static float Peak(ProcessContext ctx) => ctx.AudioOutputs.SelectMany(b => b.Take(ctx.Frames)).Select(Math.Abs).DefaultIfEmpty(0).Max();

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void エディタの有無は_スキャンの結果で決まり_不明ならtrueになる(bool bridge)
    {
        Assert.SkipUnless(Installed(NovaPath), "TDR Nova がインストールされていません");
        NodeFactoryContext.SampleRate = 48000;
        var settings = Settings(NovaPath, "TDR Nova", instrument: false);
        if (bridge) settings["bridge"] = true;
        var info = new PluginInfo(NovaPath, "", "TDR Nova", "", "", PluginKind.Effect, 64);
        try
        {
            PluginNodes.EditorTable.SetKnown([]);
            using var node = PluginNodes.Create("VST3", settings);
            var plugin = (IPluginNode)node;
            Assert.Equal(bridge, node is BridgedPluginNode);
            Assert.True(plugin.IsLoaded, plugin.Error);
            Assert.True(plugin.HasEditor); // スキャンしていない = 不明

            // TDR Nova は実際にはエディタを持つので、false になれば、ビューを作らずに、表だけを見ている
            PluginNodes.EditorTable.SetKnown([info with { HasEditor = false }]);
            Assert.False(plugin.HasEditor);
            PluginNodes.EditorTable.SetKnown([info with { HasEditor = true }]);
            Assert.True(plugin.HasEditor);
            PluginNodes.EditorTable.SetKnown([info]); // 確かめられなかった = 不明
            Assert.True(plugin.HasEditor);
        }
        finally
        {
            PluginNodes.EditorTable.SetKnown([]);
        }
    }

    [Fact]
    public void エフェクトはオーディオを通し_遅延を申告する()
    {
        Assert.SkipUnless(Installed(NovaPath), "TDR Nova がインストールされていません");
        NodeFactoryContext.SampleRate = 48000;
        using var node = new Vst3Node(Settings(NovaPath, "TDR Nova", instrument: false));
        Assert.Null(node.Error);
        // メインの入力 2ch + サイドチェイン入力 1ch (補助のバス)。出力はメインの 2ch
        Assert.Equal(3, node.Ports.Count(p => p.Kind == PortKind.Audio && p.Direction == PortDirection.Input));
        Assert.Equal(2, node.Ports.Count(p => p.Kind == PortKind.Audio && p.Direction == PortDirection.Output));
        Assert.Contains(node.Ports, p => p.Id == "in1_1" && p.Name.Contains("Sidechain"));
        Assert.True(node.LatencySamples > 0);

        node.Prepare(new EngineFormat(48000, 256));
        var ctx = new ProcessContext(3, 2, 1, 0, 256) { Frames = 256, SampleRate = 48000 };
        float peak = 0;
        for (int b = 0; b < 40; b++)
        {
            for (int c = 0; c < 2; c++)
                for (int f = 0; f < 256; f++) ctx.AudioInputs[c][f] = 0.5f * MathF.Sin(2 * MathF.PI * 440 * (b * 256 + f) / 48000f);
            node.Process(ctx);
            peak = Math.Max(peak, Peak(ctx));
        }
        Assert.InRange(peak, 0.2f, 1.0f);
    }

    [Fact]
    public void インストゥルメントはMIDIで鳴り_プログラムチェンジで音色が変わる()
    {
        Assert.SkipUnless(Installed(SynthPath), "S-MU2000 がインストールされていません");
        NodeFactoryContext.SampleRate = 48000;
        using var node = new Vst3Node(Settings(SynthPath, "S-MU2000", instrument: true));
        Assert.Null(node.Error);
        Assert.Contains(node.Ports, p => p.Kind == PortKind.Midi && p.Direction == PortDirection.Input);
        // メインの入力はない。入力は、補助のバス (A/D Input) だけ
        Assert.DoesNotContain(node.Ports, p => p.Kind == PortKind.Audio && p.Direction == PortDirection.Input && p.Id is "in1" or "in2");
        Assert.Contains(node.Ports, p => p.Kind == PortKind.Audio && p.Direction == PortDirection.Input && p.Name.Contains("A/D"));

        node.Prepare(new EngineFormat(48000, 256));
        var audioIn = node.Ports.Count(p => p.Kind == PortKind.Audio && p.Direction == PortDirection.Input);
        var ctx = new ProcessContext(audioIn, 2, 1, 0, 256) { Frames = 256, SampleRate = 48000 };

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

        Assert.Equal(0f, Play(0xB0, 64, 0, 4).Peak);               // 何も鳴らしていない
        var before = Play(0x90, 60, 100, 40);
        Play(0x80, 60, 0, 120);
        Assert.True(before.Peak > 0.001f, "ノートオンで音が出ない");

        Play(0xC0, 48, 0, 4);                                      // プログラムチェンジ
        var after = Play(0x90, 60, 100, 40);
        Assert.NotEqual(before.ZeroCrossings, after.ZeroCrossings); // 音色が変わった
    }

    [Fact]
    public void 状態を保存して復元すると_別のインスタンスでも同じ状態になる()
    {
        Assert.SkipUnless(Installed(NovaPath), "TDR Nova がインストールされていません");
        NodeFactoryContext.SampleRate = 48000;
        var settings = Settings(NovaPath, "TDR Nova", instrument: false);
        using var first = new Vst3Node(settings);
        first.CaptureState(settings);

        Assert.False(string.IsNullOrEmpty(settings["state"]?.GetValue<string>()));
        using var second = new Vst3Node(settings);
        Assert.Null(second.Error);
        Assert.Null(second.StateWarning);
        var again = new JsonObject();
        second.CaptureState(again);
        Assert.False(string.IsNullOrEmpty(again["state"]?.GetValue<string>()));
    }

    [Fact]
    public void 読み込めないプラグインは_前回のポート構成を保って無音になる()
    {
        NodeFactoryContext.SampleRate = 48000;
        var settings = new JsonObject
        {
            ["path"] = @"C:\no\such\Plugin.vst3", ["classId"] = "x", ["name"] = "なぞ",
            ["audioIn"] = 2, ["audioOut"] = 2, ["instrument"] = false, ["state"] = "AQID",
        };
        using var node = new Vst3Node(settings);

        Assert.NotNull(node.Error);
        Assert.False(node.IsLoaded);
        Assert.Equal(5, node.Ports.Count);                         // ポートは残る (接続が消えない): MIDI 入力 + オーディオ入出力 2ch ずつ
        var ctx = new ProcessContext(2, 2, 1, 0, 64) { Frames = 64, SampleRate = 48000 };
        node.Process(ctx);                                         // 例外を出さない
        var saved = new JsonObject { ["state"] = "AQID" };         // 前に保存されていた状態
        node.CaptureState(saved);
        Assert.Equal(5, saved["ports"]!.AsArray().Count);          // ポートの構成を保存し直す (次に読み込めたときのため)
        Assert.Equal("AQID", saved["state"]!.GetValue<string>());  // 読み込めなかったので、状態は上書きしない
    }
}
