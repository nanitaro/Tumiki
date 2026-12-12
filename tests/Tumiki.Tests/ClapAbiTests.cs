// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Text.Json.Nodes;
using Tumiki.Audio.Nodes;
using Tumiki.Clap;
using Tumiki.Clap.Interop;
using Tumiki.Core.Graph;
using Tumiki.Core.Plugins;
using Tumiki.Plugins;
using Tumiki.Plugins.Control;
using Tumiki.Plugins.Scanning;

namespace Tumiki.Tests;

/// <summary>
/// CLAP の相互運用の定義と、プラグインがなくても確かめられる部分のテスト。
/// 構造体の大きさとずれは、clap の C の定義 (1.2.7) を x64 の規則で並べた値と比べる (ずれると、プラグインが別の場所を読む)。
/// </summary>
public unsafe class ClapAbiTests
{
    [Fact]
    public void 構造体の大きさがCの定義と同じ()
    {
        Assert.True(Environment.Is64BitProcess);
        Assert.Equal(12, sizeof(ClapVersion));
        Assert.Equal(16, sizeof(ClapEventHeader));
        Assert.Equal(40, sizeof(ClapEventNote));
        Assert.Equal(56, sizeof(ClapEventParamValue));
        Assert.Equal(20, sizeof(ClapEventParamGesture));
        Assert.Equal(104, sizeof(ClapEventTransport));
        Assert.Equal(24, sizeof(ClapEventMidi));
        Assert.Equal(40, sizeof(ClapEventMidiSysEx));
        Assert.Equal(32, sizeof(ClapAudioBuffer));
        Assert.Equal(64, sizeof(ClapProcess));
        Assert.Equal(88, sizeof(ClapNativeHost));
        Assert.Equal(96, sizeof(ClapNativePlugin));
        Assert.Equal(88, sizeof(ClapPluginDescriptor));
        Assert.Equal(40, sizeof(ClapPluginEntry));
        Assert.Equal(288, sizeof(ClapAudioPortInfo));
        Assert.Equal(268, sizeof(ClapNotePortInfo));
        Assert.Equal(1320, sizeof(ClapParamInfo));
        Assert.Equal(12, sizeof(ClapGuiResizeHints));
        Assert.Equal(16, sizeof(ClapWindow));
        Assert.Equal(48, sizeof(ClapPluginParams));
        Assert.Equal(120, sizeof(ClapPluginGui));
        // preset-discovery と preset-load
        Assert.Equal(16, sizeof(ClapUniversalPluginId));
        Assert.Equal(88, sizeof(ClapPresetDiscoveryMetadataReceiver));
        Assert.Equal(24, sizeof(ClapPresetDiscoveryFiletype));
        Assert.Equal(32, sizeof(ClapPresetDiscoveryLocation));
        Assert.Equal(64, sizeof(ClapPresetDiscoverySoundpack));
        Assert.Equal(40, sizeof(ClapPresetDiscoveryProviderDescriptor));
        Assert.Equal(48, sizeof(ClapPresetDiscoveryProvider));
        Assert.Equal(88, sizeof(ClapPresetDiscoveryIndexer));
        Assert.Equal(24, sizeof(ClapPresetDiscoveryFactory));
        Assert.Equal(8, sizeof(ClapPluginPresetLoad));
        Assert.Equal(16, sizeof(ClapHostPresetLoad));
    }

    [Fact]
    public void preset_discoveryの構造体の項目の位置がCの定義と同じ()
    {
        ClapPresetDiscoveryLocation location;
        Assert.Equal(8, (byte*)&location.Name - (byte*)&location);
        Assert.Equal(16, (byte*)&location.Kind - (byte*)&location);
        Assert.Equal(24, (byte*)&location.Location - (byte*)&location);

        ClapPresetDiscoverySoundpack soundpack;
        Assert.Equal(8, (byte*)&soundpack.Id - (byte*)&soundpack);
        Assert.Equal(56, (byte*)&soundpack.ReleaseTimestamp - (byte*)&soundpack);

        ClapPresetDiscoveryIndexer indexer;
        Assert.Equal(16, (byte*)&indexer.Name - (byte*)&indexer);
        Assert.Equal(48, (byte*)&indexer.IndexerData - (byte*)&indexer);
        Assert.Equal(56, (byte*)&indexer.DeclareFiletype - (byte*)&indexer);
        Assert.Equal(80, (byte*)&indexer.GetExtension - (byte*)&indexer);

        ClapPresetDiscoveryMetadataReceiver receiver;
        Assert.Equal(16, (byte*)&receiver.BeginPreset - (byte*)&receiver);
        Assert.Equal(80, (byte*)&receiver.AddExtraInfo - (byte*)&receiver);

        ClapPresetDiscoveryProvider provider;
        Assert.Equal(32, (byte*)&provider.GetMetadata - (byte*)&provider);
    }

    [Fact]
    public void 構造体の項目の位置がCの定義と同じ()
    {
        ClapEventTransport transport;
        var t = (byte*)&transport;
        Assert.Equal(16, (byte*)&transport.Flags - t);
        Assert.Equal(24, (byte*)&transport.SongPosBeats - t);
        Assert.Equal(40, (byte*)&transport.Tempo - t);
        Assert.Equal(88, (byte*)&transport.BarStart - t);
        Assert.Equal(96, (byte*)&transport.BarNumber - t);
        Assert.Equal(100, (byte*)&transport.TimeSigNumerator - t);
        Assert.Equal(102, (byte*)&transport.TimeSigDenominator - t);

        ClapEventMidi midi;
        Assert.Equal(16, (byte*)&midi.PortIndex - (byte*)&midi);
        Assert.Equal(18, midi.Data - (byte*)&midi);

        ClapEventMidiSysEx sysex;
        Assert.Equal(24, (byte*)&sysex.Buffer - (byte*)&sysex);
        Assert.Equal(32, (byte*)&sysex.Size - (byte*)&sysex);

        ClapEventNote note;
        Assert.Equal(24, (byte*)&note.Key - (byte*)&note);
        Assert.Equal(32, (byte*)&note.Velocity - (byte*)&note);

        ClapEventParamValue param;
        Assert.Equal(24, (byte*)&param.Cookie - (byte*)&param);
        Assert.Equal(48, (byte*)&param.Value - (byte*)&param);

        ClapProcess process;
        Assert.Equal(16, (byte*)&process.Transport - (byte*)&process);
        Assert.Equal(40, (byte*)&process.AudioInputsCount - (byte*)&process);
        Assert.Equal(56, (byte*)&process.OutEvents - (byte*)&process);

        ClapNativeHost host;
        Assert.Equal(16, (byte*)&host.HostData - (byte*)&host);
        Assert.Equal(56, (byte*)&host.GetExtension - (byte*)&host);

        ClapParamInfo info;
        Assert.Equal(8, (byte*)&info.Cookie - (byte*)&info);
        Assert.Equal(16, info.Name - (byte*)&info);
        Assert.Equal(272, info.Module - (byte*)&info);
        Assert.Equal(1296, (byte*)&info.MinValue - (byte*)&info);

        ClapAudioPortInfo port;
        Assert.Equal(260, (byte*)&port.Flags - (byte*)&port);
        Assert.Equal(272, (byte*)&port.PortType - (byte*)&port);
        Assert.Equal(280, (byte*)&port.InPlacePair - (byte*)&port);
    }

    [Fact]
    public void イベントの一覧は時刻の順に並び_同じ時刻は積んだ順を保つ()
    {
        using var list = new ClapInputEventList();
        list.AddMidi(10, 0, 0x90, 60, 100);
        list.AddParam(0, 7, null, 0.5);
        list.AddMidi(10, 0, 0x80, 60, 0);
        list.AddNote(3, ClapEventType.NoteOn, 0, 1, 64, 0.8);
        list.SortByTime();

        Assert.Equal(4, list.Count);
        Assert.Equal(ClapEventType.ParamValue, list[0]->Type);
        Assert.Equal(ClapEventType.NoteOn, list[1]->Type);
        Assert.Equal(ClapEventType.Midi, list[2]->Type);
        Assert.Equal(0x90, ((ClapEventMidi*)list[2])->Data[0]);
        Assert.Equal(0x80, ((ClapEventMidi*)list[3])->Data[0]);
        Assert.Equal((uint)sizeof(ClapEventParamValue), list[0]->Size);

        // プラグインと同じく、関数ポインタから読む
        var native = list.List;
        Assert.Equal(4u, native->Size(native));
        Assert.Equal(ClapEventType.Midi, native->Get(native, 3)->Type);
        Assert.True(native->Get(native, 4) == null);
    }

    [Fact]
    public void SysExは本体を写し_領域を超えるものは捨てる()
    {
        using var list = new ClapInputEventList();
        byte[] reset = [0xF0, 0x7E, 0x7F, 0x09, 0x01, 0xF7];
        Assert.True(list.AddSysEx(5, 0, reset));
        reset[1] = 0; // 写したあとで元を変えても、積んだ分は変わらない
        var e = (ClapEventMidiSysEx*)list[0];
        Assert.Equal(6u, e->Size);
        Assert.Equal(0x7E, e->Buffer[1]);

        Assert.False(list.AddSysEx(0, 0, new byte[ClapInputEventList.SysExBytes]));
        list.Clear();
        Assert.True(list.AddSysEx(0, 0, new byte[ClapInputEventList.SysExBytes]));
    }

    [Fact]
    public void 出力のイベントは写して受け取り_知らない空間のものは捨てる()
    {
        using var list = new ClapOutputEventList();
        var native = list.List;
        var midi = new ClapEventMidi { Header = new ClapEventHeader { Size = (uint)sizeof(ClapEventMidi), Time = 12, Type = ClapEventType.Midi } };
        midi.Data[0] = 0x90;
        midi.Data[1] = 60;
        midi.Data[2] = 100;
        Assert.Equal(1, native->TryPush(native, &midi.Header));
        var other = midi with { Header = midi.Header with { SpaceId = 5 } };
        Assert.Equal(1, native->TryPush(native, &other.Header));

        Assert.Equal(1, list.Count);
        Assert.Equal(12u, list[0]->Time);
        Assert.Equal(60, ((ClapEventMidi*)list[0])->Data[1]);
    }

    [Fact]
    public void パラメータの値を0から1と行き来できる()
    {
        var gain = new ClapParamDesc(1, "Gain", "", -48, 12, 0, ClapParamFlags.IsAutomatable);
        Assert.Equal(0.8, gain.Normalize(0), 6);
        Assert.Equal(-48, gain.Denormalize(0));
        Assert.Equal(12, gain.Denormalize(1.5));
        Assert.Equal(0, gain.Steps);

        var mode = new ClapParamDesc(2, "Mode", "", 0, 3, 0, ClapParamFlags.IsStepped);
        Assert.Equal(3, mode.Steps);
        Assert.Equal(1, mode.Denormalize(0.4));
    }

    [Theory]
    [InlineData(@"C:\a\b.dll", "VST2")]
    [InlineData(@"C:\a\b.vst3", "VST3")]
    [InlineData(@"C:\a\b.CLAP", "CLAP")]
    public void 拡張子から形式を決める(string path, string format) => Assert.Equal(format, PluginScanService.FormatOf(path));

    [Fact]
    public void 倍率を伝えられるのはVST3とCLAP()
    {
        Assert.True(EditorScale.CanSendScale("VST3"));
        Assert.True(EditorScale.CanSendScale("CLAP"));
        Assert.False(EditorScale.CanSendScale("VST2"));
    }

    [Fact]
    public void CLAPの形式からノードの種類を決める()
    {
        var info = new PluginInfo(@"C:\x\Synth.clap", "com.example.synth", "Synth", "Example", "instrument", PluginKind.Instrument, 64, "CLAP");
        Assert.Equal(ClapNode.TypeId, PluginNodes.TypeIdFor(info));
        Assert.True(PluginNodes.IsPluginType(ClapNode.TypeId));
    }

    [Fact]
    public void 中身がDLLでない_clapは候補にしない()
    {
        var dir = Path.Combine(AppContext.BaseDirectory, "ClapAbiTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            File.WriteAllText(Path.Combine(dir, "fake.clap"), "not a dll");
            Assert.Empty(PluginScanService.EnumerateClapCandidates(dir));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void 読み込めないときは_前回のポートのまま無音のノードになる()
    {
        NodeFactoryContext.SampleRate = 48000;
        var settings = PluginNodes.CreateSettings(new PluginInfo(@"C:\nowhere\Missing.clap", "com.example.missing", "Missing", "", "", PluginKind.Instrument, 64, "CLAP"));
        settings["audioOut"] = 4;
        using var node = (ClapNode)PluginNodes.Create("CLAP", settings);

        Assert.False(node.IsLoaded);
        Assert.NotNull(node.Error);
        Assert.Equal("CLAP", node.Format);
        Assert.True(node.IsInstrument);
        Assert.Equal(4, node.Ports.Count(p => p.Kind == PortKind.Audio && p.Direction == PortDirection.Output));
        Assert.Single(node.Ports, p => p is { Kind: PortKind.Midi, Direction: PortDirection.Input, Id: "midi" });

        // 保存しても、設定はそのまま残る (状態は前のまま)
        var captured = new JsonObject();
        node.CaptureState(captured);
        Assert.Equal("com.example.missing", captured["classId"]!.GetValue<string>());
        Assert.Equal(4, captured["audioOut"]!.GetValue<int>());
    }

    [Fact]
    public void プログラムチェンジは_自動ではMIDIのまま渡す()
    {
        var router = new ProgramChangeRouter();
        var decision = router.Handle(new Tumiki.Audio.Engine.MidiMessage(0, 0xC0, 5, 0), new ClapTarget());
        Assert.Equal(ProgramAction.Forward, decision.Action);
    }

    sealed class ClapTarget : IProgramTarget
    {
        public string Format => "CLAP";
        public bool HasProgramParameter(int channel) => false;
        public int ProgramCount(int channel) => 0;
    }
}
