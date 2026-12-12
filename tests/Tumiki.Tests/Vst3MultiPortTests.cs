// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Text.Json.Nodes;
using NAudio.Vst3;
using Tumiki.Audio.Engine;
using Tumiki.Audio.Nodes;
using Tumiki.Bridge;
using Tumiki.Core.Graph;
using Tumiki.Core.Plugins;
using Tumiki.Plugins;

namespace Tumiki.Tests;

/// <summary>
/// 複数の MIDI ポート (イベント入力バス) を持つ VST3 の音源。S-MU2000 (Yamaha MU2000 のソフト音源) は、
/// ポート A〜D (パート 1〜64) と、ボード用のポート E の、5 つのイベント入力バスを持つ。
/// 以前は、最初のバスしか使えず、パート 17 以降には MIDI が届かなかった。
/// </summary>
[Collection("Plugins")]
public class Vst3MultiPortTests
{
    static string SynthPath => TestPlugins.Path("SMu2000.Vst3");

    static bool Installed => Directory.Exists(SynthPath) || File.Exists(SynthPath);

    [Fact]
    public void S_MU2000は補助入力があってもバイパスできない()
    {
        Assert.SkipUnless(Installed, "S-MU2000 がインストールされていません");
        using var node = new Vst3Node(Settings());
        Assert.Null(node.Error);
        Assert.True(node.IsInstrument);
        Assert.Contains(node.Ports, p => p.Kind == PortKind.Audio && p.Direction == PortDirection.Input);
        Assert.False(node.SupportsBypass);
        var graph = new GraphModel();
        var model = new NodeModel(Guid.NewGuid(), Vst3Node.TypeId, "S-MU2000");
        graph.AddNode(model);
        graph.SetPorts(model.Id, node.Ports, node.SupportsBypass);
        Assert.False(model.CanBypass);
    }

    static JsonObject Settings() => PluginNodes.CreateSettings(new PluginInfo(SynthPath, "", "S-MU2000", "", "", PluginKind.Instrument, 64));

    static byte[] GmOn => [0xF0, 0x7E, 0x7F, 0x09, 0x01, 0xF7];

    sealed class Rig : IDisposable
    {
        public Vst3Node Node { get; }

        public ProcessContext Context { get; }

        public Rig()
        {
            NodeFactoryContext.SampleRate = 48000;
            Node = new Vst3Node(Settings());
            Assert.Null(Node.Error);
            Node.Prepare(new EngineFormat(48000, 512));
            var midiPorts = Node.Ports.Count(p => p.Kind == PortKind.Midi && p.Direction == PortDirection.Input);
            var audioIn = Node.Ports.Count(p => p.Kind == PortKind.Audio && p.Direction == PortDirection.Input);
            Context = new ProcessContext(audioIn, 2, midiPorts, 0, 512) { Frames = 512, SampleRate = 48000 };
        }

        public void Dispose() => Node.Dispose();

        public void Run(int blocks)
        {
            for (int b = 0; b < blocks; b++)
            {
                Node.Process(Context);
                foreach (var port in Context.MidiInputs) port.Clear();
            }
        }

        /// <summary>blocks ブロック処理して、出力 (左) の、ピークとゼロ交差の数を返す。</summary>
        public (float Peak, int ZeroCrossings) Measure(int blocks)
        {
            float peak = 0; int zc = 0; float prev = 0;
            for (int b = 0; b < blocks; b++)
            {
                Node.Process(Context);
                foreach (var port in Context.MidiInputs) port.Clear();
                foreach (var v in Context.AudioOutputs[0].Take(512))
                {
                    peak = Math.Max(peak, Math.Abs(v));
                    if ((prev < 0) != (v < 0)) zc++;
                    prev = v;
                }
            }
            return (peak, zc);
        }
    }

    [Fact]
    public void 音源のMIDIポートが_バスごとに出る_最初のポートのIDは今までどおり()
    {
        Assert.SkipUnless(Installed, "S-MU2000 がありません");
        using var rig = new Rig();
        var ports = rig.Node.Ports.Where(p => p.Kind == PortKind.Midi && p.Direction == PortDirection.Input).ToList();

        Assert.Equal(5, ports.Count);
        Assert.Equal("midi", ports[0].Id); // 保存ファイルの互換のため、最初のポートは、今までどおり
        Assert.Equal(["midi", "midi2", "midi3", "midi4", "midi5"], ports.Select(p => p.Id));
        Assert.Contains("Part 1-16", ports[0].Name);
        Assert.Contains("Part 17-32", ports[1].Name);
        Assert.Contains("Part 49-64", ports[3].Name);
    }

    [Fact]
    public void ポートごとにチャンネルとユニットの対応が答えられ_ポートが違えばユニットも違う()
    {
        Assert.SkipUnless(Installed, "S-MU2000 がありません");
        using var module = Vst3Module.Load(SynthPath);
        var info = module.GetClasses().First(c => c.IsAudioModule && c.Name == "S-MU2000");
        using var plugin = module.CreatePlugin(info, 48000, 512, new Vst3PluginOptions { Realtime = true, AllowAnyChannelCount = true });

        Assert.True(plugin.EventInputBuses.Count >= 4);
        var units = Enumerable.Range(0, 4).Select(bus => plugin.UnitIdForChannel(0, bus)).ToList();
        Assert.All(units, u => Assert.True(u >= 0, "getUnitByBus が答えない"));
        Assert.Equal(4, units.Distinct().Count()); // ポート A〜D のチャンネル 1 は、別々のパート (ユニット)
        Assert.NotNull(plugin.ProgramChangeParameterForChannel(0, 1));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void ポートAからDのどれに送っても_音が出る(int port)
    {
        Assert.SkipUnless(Installed, "S-MU2000 がありません");
        using var rig = new Rig();

        rig.Context.MidiInputs[port].AddSysEx(0, GmOn); // どのポートでも、そのポートのパートが GM の初期状態になる
        rig.Run(200);
        rig.Context.MidiInputs[port].Add(new MidiMessage(0, 0x90, 60, 100)); // そのポートのチャンネル 1
        var sound = rig.Measure(100);

        Assert.True(sound.Peak > 0.001f, $"ポート {(char)('A' + port)} に送ったノートが鳴らない (ピーク {sound.Peak})");
    }

    [Fact]
    public void ポートBのプログラムチェンジで_ポートBの音色が変わる()
    {
        Assert.SkipUnless(Installed, "S-MU2000 がありません");
        using var rig = new Rig();
        rig.Context.MidiInputs[1].AddSysEx(0, GmOn);
        rig.Run(200);

        (float Peak, int ZeroCrossings) Play(int program)
        {
            rig.Context.MidiInputs[1].Add(new MidiMessage(0, 0xC0, (byte)program, 0));
            rig.Run(20);
            rig.Context.MidiInputs[1].Add(new MidiMessage(0, 0x90, 60, 100));
            var sound = rig.Measure(60);
            rig.Context.MidiInputs[1].Add(new MidiMessage(0, 0x80, 60, 0));
            rig.Run(150);
            return sound;
        }

        var piano = Play(0);
        var strings = Play(48);
        Assert.True(piano.Peak > 0.001f && strings.Peak > 0.001f, "音が出ない");
        Assert.NotEqual(piano.ZeroCrossings, strings.ZeroCrossings);
    }

    [Fact]
    public void 最初のポートの動きは変わらない_ほかのポートへ送ってもルーターの状態は動かない()
    {
        Assert.SkipUnless(Installed, "S-MU2000 がありません");
        using var rig = new Rig();
        rig.Context.MidiInputs[0].Add(new MidiMessage(0, 0xC0, 5, 0));
        rig.Context.MidiInputs[2].Add(new MidiMessage(0, 0xC0, 9, 0));
        rig.Run(4);

        var status = rig.Node.ControlSurface.Snapshot();
        Assert.Equal(5, status[0].Program); // 最初のポートのチャンネル 1 の状態だけが記録される
    }

    [Fact]
    public void ブリッジの共有メモリで_MIDIのポートの番号が往復する()
    {
        var name = $@"Local\TumikiPortTest_{Guid.NewGuid():N}";
        using var host = new BridgeShm(name, 0, 2, 256, create: true);
        using var client = new BridgeShm(name, 0, 2, 256, create: false);

        client.MidiIn[0] = new BridgeMidi { Offset = 3, Status = 0x90, Data1 = 60, Data2 = 100, Port = 3 };
        client.MidiIn[1] = BridgeMidi.ForSysEx(9, 1234, port: 2);

        Assert.Equal(3, host.MidiIn[0].Port);
        Assert.Equal(0x90, host.MidiIn[0].Status);
        Assert.Equal(2, host.MidiIn[1].Port);
        Assert.Equal(1234, host.MidiIn[1].SysExPosition);
        Assert.Equal(0, host.MidiIn[2].Port); // 既定は最初のポート
    }
}
