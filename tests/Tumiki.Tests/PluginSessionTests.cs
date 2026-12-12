// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using Tumiki.Audio.Engine;
using Tumiki.Audio.Nodes;
using Tumiki.Audio.Session;
using Tumiki.Core.Graph;
using Tumiki.Core.Plugins;
using Tumiki.Core.Project;
using Tumiki.Plugins;

namespace Tumiki.Tests;

/// <summary>プラグインを含むグラフの保存・読み込みと、遅延補償。実際のプラグインが入っていない環境では飛ばす。</summary>
[Collection("Plugins")]
public class PluginSessionTests
{
    static string NovaPath => TestPlugins.Path("TdrNova.Vst3");

    static bool Installed(string path) => Directory.Exists(path) || File.Exists(path);

    static PluginSessionTests() => PluginNodes.Register();

    static PluginInfo Nova() => new(NovaPath, "", "TDR Nova", "", "Fx|EQ", PluginKind.Effect, 64);

    [Fact]
    public void プラグインを含むプロジェクトを保存して読み込むと_接続と状態が戻る()
    {
        Assert.SkipUnless(Installed(NovaPath), "TDR Nova がインストールされていません");
        using var session = new GraphSession();
        var tone = session.AddNode(TestToneNode.TypeId, 0, 0);
        var plugin = session.AddNode(Vst3Node.TypeId, 200, 0, PluginNodes.CreateSettings(Nova()), "TDR Nova");
        var gain = session.AddNode(GainNode.TypeId, 400, 0);
        Assert.Equal(ConnectionCheck.Ok, session.Connect(new(tone.Id, "out1", plugin.Id, "in1")));
        Assert.Equal(ConnectionCheck.Ok, session.Connect(new(plugin.Id, "out1", gain.Id, "in1")));

        var json = session.Save().ToJson();

        using var loaded = new GraphSession();
        var warnings = loaded.Load(ProjectDocument.FromJson(json));
        Assert.Empty(warnings);
        Assert.Equal(3, loaded.Graph.Nodes.Count);
        Assert.Equal(2, loaded.Graph.Connections.Count);
        var node = Assert.IsType<Vst3Node>(loaded.GetNode(plugin.Id));
        Assert.Null(node.Error);
        Assert.Null(node.StateWarning);
        Assert.Equal("TDR Nova", loaded.Graph.FindNode(plugin.Id)!.Name);
    }

    static string Vst2SynthPath => TestPlugins.Path("SoundCanvasVA.Vst2");
    static string Vst2GainPath => TestPlugins.Path("BitShiftGain.Vst2");

    [Fact]
    public void VST2を含むプロジェクトを保存して読み込むと_VST3と混在していても接続と状態が戻る()
    {
        Assert.SkipUnless(File.Exists(Vst2GainPath) && Installed(NovaPath), "BitShiftGain64 と TDR Nova が必要です");
        using var session = new GraphSession();
        var tone = session.AddNode(TestToneNode.TypeId, 0, 0);
        var vst2 = new PluginInfo(Vst2GainPath, "0", "BitShiftGain", "airwindows", "Effect", PluginKind.Effect, 64, "VST2");
        var first = session.AddNode(PluginNodes.TypeIdFor(vst2), 200, 0, PluginNodes.CreateSettings(vst2), vst2.Name);
        var second = session.AddNode(Vst3Node.TypeId, 400, 0, PluginNodes.CreateSettings(Nova()), "TDR Nova");
        Assert.Equal(ConnectionCheck.Ok, session.Connect(new(tone.Id, "out1", first.Id, "in1")));
        Assert.Equal(ConnectionCheck.Ok, session.Connect(new(first.Id, "out1", second.Id, "in1")));

        var json = session.Save().ToJson();

        using var loaded = new GraphSession();
        Assert.Empty(loaded.Load(ProjectDocument.FromJson(json)));
        Assert.Equal(2, loaded.Graph.Connections.Count);
        var a = Assert.IsType<Vst2Node>(loaded.GetNode(first.Id));
        var b = Assert.IsType<Vst3Node>(loaded.GetNode(second.Id));
        Assert.Null(a.Error);
        Assert.Null(a.StateWarning);
        Assert.Null(b.Error);
    }

    [Fact]
    public void VST2のインストゥルメントを含むグラフで_MIDI入力の接続が作れる()
    {
        Assert.SkipUnless(File.Exists(Vst2SynthPath), "SOUND Canvas VA がインストールされていません");
        using var session = new GraphSession();
        var midi = session.AddNode(MidiInputNode.TypeId, 0, 0);
        var info = new PluginInfo(Vst2SynthPath, "0", "SOUND Canvas VA", "Roland", "Instrument", PluginKind.Instrument, 64, "VST2");
        var synth = session.AddNode(PluginNodes.TypeIdFor(info), 200, 0, PluginNodes.CreateSettings(info), info.Name);

        Assert.Equal(ConnectionCheck.Ok, session.Connect(new(midi.Id, "out", synth.Id, "midi")));
    }

    [Fact]
    public void サイドチェインは_グラフでつないだときだけ有効になり_外すと無効に戻る()
    {
        Assert.SkipUnless(Installed(NovaPath), "TDR Nova がインストールされていません");
        using var session = new GraphSession();
        var tone = session.AddNode(TestToneNode.TypeId, 0, 0);
        var nova = session.AddNode(Vst3Node.TypeId, 200, 0, PluginNodes.CreateSettings(Nova()), "TDR Nova");
        var node = Assert.IsType<Vst3Node>(session.GetNode(nova.Id));
        Assert.False(node.IsBusActive(input: true, 1));

        var connection = new ConnectionModel(tone.Id, "out1", nova.Id, "in1_1");
        Assert.Equal(ConnectionCheck.Ok, session.Connect(connection));
        Assert.True(node.IsBusActive(input: true, 1));

        // 保存して読み込み直しても、つながっていれば有効のまま
        using var loaded = new GraphSession();
        loaded.Load(ProjectDocument.FromJson(session.Save().ToJson()));
        Assert.True(Assert.IsType<Vst3Node>(loaded.GetNode(nova.Id)).IsBusActive(input: true, 1));

        session.Disconnect(connection);
        Assert.False(node.IsBusActive(input: true, 1));
    }

    [Fact]
    public void 読み込めないプラグインでも_接続は消えない()
    {
        var settings = new System.Text.Json.Nodes.JsonObject
        {
            ["path"] = @"C:\no\such\Plugin.vst3", ["classId"] = "x", ["name"] = "なぞ", ["audioIn"] = 2, ["audioOut"] = 2, ["instrument"] = false,
        };
        var document = new ProjectDocument
        {
            Nodes =
            [
                new NodeDocument { Id = Guid.Parse("00000000-0000-0000-0000-00000000000a"), TypeId = TestToneNode.TypeId, Name = "tone" },
                new NodeDocument { Id = Guid.Parse("00000000-0000-0000-0000-00000000000b"), TypeId = Vst3Node.TypeId, Name = "なぞ", Settings = settings },
            ],
            Connections = [new(Guid.Parse("00000000-0000-0000-0000-00000000000a"), "out1", Guid.Parse("00000000-0000-0000-0000-00000000000b"), "in1")],
        };
        using var session = new GraphSession();

        var warnings = session.Load(document);

        Assert.Empty(warnings);
        Assert.Single(session.Graph.Connections);
        Assert.NotNull(Assert.IsType<Vst3Node>(session.GetNode(Guid.Parse("00000000-0000-0000-0000-00000000000b"))).Error);
    }

    [Fact]
    public void プラグインの遅延に合わせて_並列の経路がそろえられる()
    {
        Assert.SkipUnless(Installed(NovaPath), "TDR Nova がインストールされていません");
        using var session = new GraphSession();
        var tone = session.AddNode(TestToneNode.TypeId, 0, 0);
        var plugin = session.AddNode(Vst3Node.TypeId, 200, 0, PluginNodes.CreateSettings(Nova()), "TDR Nova");
        var gain = session.AddNode(GainNode.TypeId, 400, 0);
        session.Connect(new(tone.Id, "out1", plugin.Id, "in1"));
        session.Connect(new(tone.Id, "out2", plugin.Id, "in2"));
        session.Connect(new(plugin.Id, "out1", gain.Id, "in1"));
        session.Connect(new(tone.Id, "out1", gain.Id, "in1")); // 遅延のない経路が、プラグインを通る経路と合流する
        var latency = Assert.IsType<Vst3Node>(session.GetNode(plugin.Id)).LatencySamples;
        Assert.True(latency > 0);

        var nodes = session.Graph.Nodes.ToDictionary(n => n.Id, n => session.GetNode(n.Id)!);
        var plan = RenderPlan.Build(session.Graph, nodes, new EngineFormat(48000, 256));

        Assert.Equal(latency, plan.MaxLatencySamples);
    }
}
