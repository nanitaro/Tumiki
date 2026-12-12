// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using Tumiki.Audio.Engine;
using Tumiki.Audio.Nodes;
using Tumiki.Core.Graph;
using Tumiki.Core.Plugins;
using Tumiki.Plugins;
using Tumiki.Vst2;
using Tumiki.Vst2.Interop;

namespace Tumiki.Tests;

/// <summary>VST2 の補助バス (ポートの名前、つながったときだけの受け渡し) と、プラグインが出す MIDI の受け口。入っていない環境では飛ばす。</summary>
[Collection("Plugins")]
public class Vst2AuxTests
{
    static string ElementFxPath => TestPlugins.Path("KvElementFx.Vst2");
    static string ElementPath => TestPlugins.Path("KvElement.Vst2");
    static string GainPath => TestPlugins.Path("BitShiftGain.Vst2");

    static JsonObject Settings(string path, string name, bool instrument) => PluginNodes.CreateSettings(
        new PluginInfo(path, "0", name, "", "", instrument ? PluginKind.Instrument : PluginKind.Effect, 64, "VST2"));

    [Fact]
    public void ピンが3本以上のプラグインでは_プラグインが答えたラベルがポートの名前になる()
    {
        Assert.SkipUnless(File.Exists(ElementFxPath), "KV-Element-FX がありません");
        NodeFactoryContext.SampleRate = 48000;
        using var node = new Vst2Node(Settings(ElementFxPath, "Element FX", instrument: false));
        Assert.Null(node.Error);

        var inputs = node.Ports.Where(p => p.Kind == PortKind.Audio && p.Direction == PortDirection.Input).ToList();
        Assert.Equal(32, inputs.Count); // 1 方向 32 ポートまで
        Assert.Equal(("in1", "Main L"), (inputs[0].Id, inputs[0].Name));
        Assert.Equal(("in2", "Main R"), (inputs[1].Id, inputs[1].Name));
        Assert.Equal(("in3", "Aux 1 L"), (inputs[2].Id, inputs[2].Name));
        Assert.Equal("Aux 1 R", inputs[3].Name);
        Assert.Contains(node.Ports, p => p.Kind == PortKind.Midi && p.Direction == PortDirection.Output); // MIDI を出せるプラグイン
    }

    [Fact]
    public void ピンが2本以下のプラグインでは_ポートの名前は番号のまま()
    {
        Assert.SkipUnless(File.Exists(GainPath), "BitShiftGain64 がありません");
        NodeFactoryContext.SampleRate = 48000;
        using var node = new Vst2Node(Settings(GainPath, "BitShiftGain", instrument: false));
        Assert.Equal(["1", "2"], node.Ports.Where(p => p.Kind == PortKind.Audio && p.Direction == PortDirection.Input).Select(p => p.Name));
    }

    [Fact]
    public void インストゥルメントでも_補助の入力は出る_メインの入力は出ない()
    {
        Assert.SkipUnless(File.Exists(ElementPath), "KV-Element がありません");
        NodeFactoryContext.SampleRate = 48000;
        using var node = new Vst2Node(Settings(ElementPath, "Element", instrument: true));
        var inputs = node.Ports.Where(p => p.Kind == PortKind.Audio && p.Direction == PortDirection.Input).ToList();
        Assert.Equal("in3", inputs[0].Id);
        Assert.Equal("Aux 1 L", inputs[0].Name);
        Assert.DoesNotContain(inputs, p => p.Id is "in1" or "in2");
    }

    [Fact]
    public void 補助の入力は_つながっていてもいなくても_処理は止まらず_つなぎ替えもできる()
    {
        Assert.SkipUnless(File.Exists(ElementFxPath), "KV-Element-FX がありません");
        NodeFactoryContext.SampleRate = 48000;
        using var node = new Vst2Node(Settings(ElementFxPath, "Element FX", instrument: false));
        node.Prepare(new EngineFormat(48000, 512));
        var inputs = node.Ports.Count(p => p.Kind == PortKind.Audio && p.Direction == PortDirection.Input);
        var outputs = node.Ports.Count(p => p.Kind == PortKind.Audio && p.Direction == PortDirection.Output);
        var context = new ProcessContext(inputs, outputs, 1, 1, 512) { Frames = 512, SampleRate = 48000 };
        foreach (var buffer in context.AudioInputs) Array.Fill(buffer, 0.25f);

        var all = node.Ports.Where(p => p.Kind == PortKind.Audio && p.Direction == PortDirection.Input).Select(p => p.Id).ToHashSet();
        var none = new HashSet<string>();
        // つなぐ → 外す → つなぐ、を繰り返しながら処理する (外した入力のバッファは無音に戻る)
        foreach (var connected in new[] { all, none, all, none })
        {
            node.OnConnectionsChanged(connected, new HashSet<string>());
            for (int i = 0; i < 5; i++) node.Process(context);
        }
        Assert.Null(node.Error);
    }

    [Fact]
    public void 読み込めないプラグインでも_前回のポートの名前を保つ()
    {
        Assert.SkipUnless(File.Exists(ElementFxPath), "KV-Element-FX がありません");
        NodeFactoryContext.SampleRate = 48000;
        var settings = Settings(ElementFxPath, "Element FX", instrument: false);
        using (var node = new Vst2Node(settings)) node.CaptureState(settings);

        settings["path"] = @"C:\存在しない\Missing.dll";
        using var missing = new Vst2Node(settings);
        Assert.NotNull(missing.Error);
        Assert.Contains(missing.Ports, p => p.Id == "in3" && p.Name == "Aux 1 L");
    }

    [Fact]
    public unsafe void プラグインが出したMIDIは_ホストの受け口で拾われ_SysExは無視される()
    {
        Assert.SkipUnless(File.Exists(GainPath), "BitShiftGain64 がありません");
        using var plugin = Vst2Plugin.Load(GainPath);

        // VstEvents: [個数][予約][イベントへのポインタ x 3]。イベントは、MIDI 2 件と SysEx 1 件
        var events = (VstEvents*)NativeMemory.AllocZeroed((nuint)VstEvents.SizeFor(3));
        var first = (VstMidiEvent*)NativeMemory.AllocZeroed((nuint)sizeof(VstMidiEvent));
        var second = (VstMidiEvent*)NativeMemory.AllocZeroed((nuint)sizeof(VstMidiEvent));
        var sysex = (VstMidiSysExEvent*)NativeMemory.AllocZeroed((nuint)sizeof(VstMidiSysExEvent));
        try
        {
            *first = new VstMidiEvent { Type = VstEventType.Midi, Offset = 10 };
            first->Data[0] = 0x93; first->Data[1] = 64; first->Data[2] = 100;
            *second = new VstMidiEvent { Type = VstEventType.Midi, Offset = 200 };
            second->Data[0] = 0x83; second->Data[1] = 64; second->Data[2] = 0;
            *sysex = new VstMidiSysExEvent { Type = VstEventType.MidiSysEx };
            events->Count = 3;
            events->Events[0] = (VstEvent*)first;
            events->Events[1] = (VstEvent*)sysex;
            events->Events[2] = (VstEvent*)second;

            plugin.ReceiveEvents((byte*)events);

            var received = plugin.MidiOut.ToArray();
            Assert.Equal(2, received.Length);
            Assert.Equal(new Vst2MidiOut(10, 0x93, 64, 100), received[0]);
            Assert.Equal(new Vst2MidiOut(200, 0x83, 64, 0), received[1]);
        }
        finally
        {
            NativeMemory.Free(events);
            NativeMemory.Free(first);
            NativeMemory.Free(second);
            NativeMemory.Free(sysex);
        }
    }
}
