// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Diagnostics;
using System.Text.Json.Nodes;
using NAudio.Midi;
using Tumiki.Audio.Devices;
using Tumiki.Audio.Engine;
using Tumiki.Audio.Nodes;
using Tumiki.Audio.Session;
using Tumiki.Bridge;
using Tumiki.Core.Devices;
using Tumiki.Core.Plugins;
using Tumiki.Plugins;
using Tumiki.Vst2;
using Tumiki.Vst2.Interop;
using MidiMessage = Tumiki.Audio.Engine.MidiMessage;

namespace Tumiki.Tests;

/// <summary>
/// SysEx (GM / GS / XG のリセットなど) が、MIDI の入口から、ノード、プラグイン、出口まで通ること。
/// 以前は、短い (3 バイトの) メッセージしか通せず、SysEx は黙って捨てられていた。
/// </summary>
[Collection("Plugins")]
public class MidiSysExTests
{
    static readonly byte[] GsReset = [0xF0, 0x41, 0x10, 0x42, 0x12, 0x40, 0x00, 0x7F, 0x00, 0x41, 0xF7];
    static readonly byte[] GmOn = [0xF0, 0x7E, 0x7F, 0x09, 0x01, 0xF7];
    static readonly byte[] XgOn = [0xF0, 0x43, 0x10, 0x4C, 0x00, 0x00, 0x7E, 0x00, 0xF7];

    // ---- MidiBuffer ----

    [Fact]
    public void バッファは_SysExの本体を持ち_別のバッファへ本体ごと写せる()
    {
        var a = new MidiBuffer();
        a.Add(new MidiMessage(0, 0x90, 60, 100));
        Assert.True(a.AddSysEx(10, GsReset));
        a.Add(new MidiMessage(20, 0x80, 60, 0));

        Assert.Equal(3, a.Count);
        Assert.True(a.Messages[1].IsSysEx);
        Assert.Equal(GsReset, a.GetSysEx(a.Messages[1]).ToArray());
        Assert.Empty(a.GetSysEx(a.Messages[0]).ToArray()); // SysEx でないものは空

        var b = new MidiBuffer();
        b.AddSysEx(1, GmOn); // 先にほかの SysEx があっても、Link は付け替わる
        b.AddRange(a);
        Assert.Equal(4, b.Count);
        Assert.Equal(GmOn, b.GetSysEx(b.Messages[0]).ToArray());
        Assert.Equal(GsReset, b.GetSysEx(b.Messages[2]).ToArray());
        Assert.Equal(10, b.Messages[2].Offset);
    }

    [Fact]
    public void バッファは_並べ替えても_SysExの本体との対応が保たれる()
    {
        var buffer = new MidiBuffer();
        buffer.AddSysEx(30, XgOn);
        buffer.Add(new MidiMessage(10, 0xB0, 7, 100));
        buffer.AddSysEx(20, GsReset);
        buffer.SortByOffset();

        Assert.Equal([10, 20, 30], buffer.Messages.ToArray().Select(m => m.Offset));
        Assert.Equal(GsReset, buffer.GetSysEx(buffer.Messages[1]).ToArray());
        Assert.Equal(XgOn, buffer.GetSysEx(buffer.Messages[2]).ToArray());
    }

    [Fact]
    public void バッファは_入りきらないSysExを捨てて数え_消すと空になる()
    {
        var buffer = new MidiBuffer(capacity: 8, sysExBytes: 16);
        Assert.True(buffer.AddSysEx(0, GsReset));                // 11 バイト
        Assert.False(buffer.AddSysEx(0, GsReset));               // 残りは 5 バイト: 入らない
        Assert.False(buffer.AddSysEx(0, []));                    // 空は足さない
        Assert.False(buffer.Add(new MidiMessage(0, 0xF0, 0, 0))); // SysEx は、本体なしでは足せない
        Assert.Equal(1, buffer.Count);
        Assert.Equal(3, buffer.Dropped);

        buffer.Clear();
        Assert.Equal(0, buffer.Count);
        Assert.True(buffer.AddSysEx(0, GsReset)); // 領域が空に戻っている
    }

    // ---- 入力 ----

    sealed class FakeInput : IMidiInput
    {
        public event EventHandler<MidiInMessageEventArgs>? MessageReceived;

        public event EventHandler<MidiInSysexMessageEventArgs>? SysexMessageReceived;

        public void Start() { }

        public void Stop() { }

        public void Dispose() { }

        public void Short(int raw) => MessageReceived?.Invoke(this, new MidiInMessageEventArgs(raw, TimeSpan.Zero));

        public void SysEx(params byte[] data) => SysexMessageReceived?.Invoke(this, new MidiInSysexMessageEventArgs(data, TimeSpan.Zero));
    }

    static MidiBuffer Drain(MidiInputDevice device)
    {
        var clock = new MidiRenderClock(48000, 0);
        clock.Start(Stopwatch.GetTimestamp() + Stopwatch.Frequency);
        device.Drain(480, 0, clock);
        return device.Block;
    }

    static MidiInputDevice NewInput(out FakeInput fake)
    {
        fake = new FakeInput();
        return new MidiInputDevice(new MidiDeviceRef(MidiApi.WinMM, "fake", "fake"), fake);
    }

    [Fact]
    public void 入力は_SysExを短いメッセージと同じ順序で届ける()
    {
        using var device = NewInput(out var fake);
        fake.Short(0x90 | (60 << 8) | (100 << 16));
        fake.SysEx(GsReset);
        fake.Short(0xC1 | (5 << 8));

        var block = Drain(device);
        Assert.Equal(3, block.Count);
        Assert.Equal(0x90, block.Messages[0].Status);
        Assert.True(block.Messages[1].IsSysEx);
        Assert.Equal(GsReset, block.GetSysEx(block.Messages[1]).ToArray());
        Assert.Equal(0xC1, block.Messages[2].Status);
        Assert.Equal(1, device.SysExReceived);
    }

    [Fact]
    public void 入力は_分けて届いた長いSysExを_F7が来るまでためて1つにする()
    {
        using var device = NewInput(out var fake);
        fake.SysEx([.. GsReset.Take(4)]);                // F0 41 10 42
        fake.SysEx([.. GsReset.Skip(4).Take(4)]);        // 12 40 00 7F
        Assert.Equal(0, Drain(device).Count);            // まだ終わっていない
        fake.SysEx([.. GsReset.Skip(8)]);                // 00 41 F7

        var block = Drain(device);
        Assert.Equal(1, block.Count);
        Assert.Equal(GsReset, block.GetSysEx(block.Messages[0]).ToArray());
    }

    [Fact]
    public void 入力は_終わらなかったSysExを_新しいF0で捨て_F0のないものにはF0を足す()
    {
        using var device = NewInput(out var fake);
        fake.SysEx(0xF0, 0x41, 0x10); // 終わらないまま
        fake.SysEx(GmOn);             // 新しい SysEx: 前のものは捨てる
        fake.SysEx(0x7E, 0x7F, 0x09, 0x03, 0xF7); // F0 のない形 (先頭を足す)

        var block = Drain(device);
        Assert.Equal(2, block.Count);
        Assert.Equal(GmOn, block.GetSysEx(block.Messages[0]).ToArray());
        Assert.Equal([0xF0, 0x7E, 0x7F, 0x09, 0x03, 0xF7], block.GetSysEx(block.Messages[1]).ToArray());
    }

    [Fact]
    public void 入力は_大量のSysExが続けて届いても取りこぼさない()
    {
        // ファイルの先頭で、GS の設定の SysEx が、数十個続けて届く
        using var device = NewInput(out var fake);
        for (int i = 0; i < 60; i++) fake.SysEx([0xF0, 0x41, 0x10, 0x42, 0x12, 0x40, 0x01, (byte)i, 0x00, 0x00, 0xF7]);

        var block = Drain(device);
        Assert.Equal(60 - block.Dropped, block.Count);
        Assert.Equal(0, device.Overflows);
        // 1 ブロックに入れられる SysEx は上限があるが (64 件)、60 件は入る
        Assert.Equal(60, block.Count);
        Assert.Equal((byte)59, block.GetSysEx(block.Messages[59])[7]);
    }

    // ---- 出力 ----

    sealed class FakeOutput : IMidiOutput
    {
        public List<string> Calls { get; } = [];

        public void Send(int message) { lock (Calls) Calls.Add($"short {message:X6}"); }

        public void SendBuffer(byte[] byteBuffer) { lock (Calls) Calls.Add("long " + Convert.ToHexString(byteBuffer)); }

        public void Dispose() { }
    }

    [Fact]
    public void 出力は_SysExを短いメッセージと同じ順序で送る()
    {
        var fake = new FakeOutput();
        using (var device = new MidiOutputDevice(new MidiDeviceRef(MidiApi.WinMM, "fake", "fake"), fake))
        {
            device.Start();
            device.Block.Add(new MidiMessage(0, 0x90, 60, 100));
            device.Block.AddSysEx(5, GsReset);
            device.Block.Add(new MidiMessage(9, 0xC1, 5, 0));
            var clock = new MidiRenderClock(48000, 0);
            clock.Start(Stopwatch.GetTimestamp());
            device.Flush(0, clock);
            var end = Environment.TickCount64 + 5000;
            while (Environment.TickCount64 < end) { lock (fake.Calls) { if (fake.Calls.Count >= 3) break; } Thread.Sleep(10); }
        }

        Assert.Equal(["short 643C90", "long " + Convert.ToHexString(GsReset), "short 0005C1"], fake.Calls.Take(3));
        Assert.Equal(["short 0040B0", "short 0078B0", "short 007BB0"], fake.Calls.Skip(3));
    }

    // ---- ノードを通る ----

    [Fact]
    public void MIDIチャンネル変換は_SysExを本体ごとそのまま流す()
    {
        using var node = new MidiChannelNode(new JsonObject { ["from"] = 1, ["to"] = 5 });
        var ctx = new ProcessContext(0, 0, 1, 1, 480) { Frames = 480, SampleRate = 48000 };
        ctx.MidiInputs[0].Add(new MidiMessage(0, 0x90, 60, 100)); // ch1 → ch5
        ctx.MidiInputs[0].AddSysEx(3, GsReset);
        node.Process(ctx);

        var output = ctx.MidiOutputs[0];
        Assert.Equal(2, output.Count);
        Assert.Equal(0x94, output.Messages[0].Status);
        Assert.Equal(GsReset, output.GetSysEx(output.Messages[1]).ToArray());
    }

    [Fact]
    public void サブグラフの中も_SysExが通る()
    {
        using var session = new GraphSession();
        var before = session.AddNode(MidiMonitorNode.TypeId, 0, 0);
        var convert = session.AddNode(MidiChannelNode.TypeId, 200, 0);
        var after = session.AddNode(MidiMonitorNode.TypeId, 400, 0);
        session.Connect(new(before.Id, "out", convert.Id, "in"));
        session.Connect(new(convert.Id, "out", after.Id, "in"));
        var group = session.Group([convert.Id]);

        var node = (SubgraphNode)session.GetNode(group.Id)!;
        node.Prepare(new EngineFormat(48000, 480));
        var ctx = new ProcessContext(0, 0, 1, 1, 480) { Frames = 480, SampleRate = 48000 };
        ctx.MidiInputs[0].AddSysEx(0, XgOn);
        node.Process(ctx);

        Assert.Equal(1, ctx.MidiOutputs[0].Count);
        Assert.Equal(XgOn, ctx.MidiOutputs[0].GetSysEx(ctx.MidiOutputs[0].Messages[0]).ToArray());
    }

    [Fact]
    public void MIDIモニターは_SysExの名前と中身を出す()
    {
        using var monitor = new MidiMonitorNode(new JsonObject());
        var ctx = new ProcessContext(0, 0, 1, 1, 480) { Frames = 480, SampleRate = 48000 };
        ctx.MidiInputs[0].AddSysEx(0, GsReset);
        ctx.MidiInputs[0].Add(new MidiMessage(1, 0x90, 60, 100));
        monitor.Process(ctx);

        var recent = monitor.Recent(10);
        Assert.Equal(2, recent.Count);
        Assert.Contains("ノートオン", recent[0].Describe());
        Assert.StartsWith("GS リセット", recent[1].Describe());
        Assert.Contains("F0 41 10 42 12 40 00 7F 00 41 F7", recent[1].Describe());
        Assert.Equal(1, ctx.MidiOutputs[0].Count - 1); // 通したものは、そのまま出力にも出ている
    }

    [Theory]
    [InlineData("F0 7E 7F 09 01 F7", "GM システム ON")]
    [InlineData("F0 7E 7F 09 03 F7", "GM2 システム ON")]
    [InlineData("F0 7E 7F 09 02 F7", "GM システム OFF")]
    [InlineData("F0 41 10 42 12 40 00 7F 00 41 F7", "GS リセット")]
    [InlineData("F0 41 10 42 12 40 12 15 01 18 F7", "GS パート 2 のリズムパート指定: ドラムマップ 1")]
    [InlineData("F0 41 10 42 12 40 1A 15 00 11 F7", "GS パート 11 のリズムパート指定: なし (通常の音色)")]
    [InlineData("F0 41 10 42 12 40 10 15 02 19 F7", "GS パート 10 のリズムパート指定: ドラムマップ 2")]
    [InlineData("F0 43 10 4C 00 00 7E 00 F7", "XG システム ON")]
    [InlineData("F0 43 10 4C 08 09 07 01 F7", "XG パート 10 のモード: ドラム 1")]
    [InlineData("F0 7F 7F 04 01 00 40 F7", "マスターボリューム 8192")]
    public void SysExの名前がわかる(string hex, string expected)
    {
        var bytes = Convert.FromHexString(hex.Replace(" ", ""));
        Assert.StartsWith(expected, SysExInfo.Describe(bytes, bytes.Length));
    }

    [Fact]
    public void 名前のわからないSysExは_メーカーIDと長さを出す()
    {
        var bytes = new byte[40];
        bytes[0] = 0xF0;
        bytes[1] = 0x44;
        bytes[39] = 0xF7;
        var text = SysExInfo.Describe(bytes.AsSpan(0, 16), bytes.Length);
        Assert.StartsWith("SysEx F0 44", text);
        Assert.Contains("全体 40 バイト", text);
    }

    // ---- ブリッジ ----

    [Fact]
    public void ブリッジの共有メモリで_SysExの本体が往復する()
    {
        var pool = new byte[BridgeShm.SysExPoolBytes];
        var used = 0;
        var first = BridgeSysEx.TryWrite(pool, ref used, GsReset);
        var second = BridgeSysEx.TryWrite(pool, ref used, XgOn);

        Assert.Equal(0, first);
        Assert.Equal(2 + GsReset.Length, second);
        Assert.Equal(GsReset, BridgeSysEx.Read(pool, first).ToArray());
        Assert.Equal(XgOn, BridgeSysEx.Read(pool, second).ToArray());

        // 位置は、MIDI の項目の中に、2 バイトで入る
        var entry = BridgeMidi.ForSysEx(77, 30000);
        Assert.Equal(0xF0, entry.Status);
        Assert.Equal(30000, entry.SysExPosition);
        Assert.Equal(77, entry.Offset);

        // 入りきらないときは -1。範囲外の位置は空
        used = pool.Length - 4;
        Assert.Equal(-1, BridgeSysEx.TryWrite(pool, ref used, GsReset));
        Assert.Empty(BridgeSysEx.Read(pool, pool.Length - 1).ToArray());
    }

    [Fact]
    public void ブリッジの共有メモリは_作って開き_SysExの領域を両側で見られる()
    {
        var name = $@"Local\TumikiSysExTest_{Guid.NewGuid():N}";
        using var host = new BridgeShm(name, 2, 2, 256, create: true);
        using var client = new BridgeShm(name, 2, 2, 256, create: false);

        var used = 0;
        BridgeSysEx.TryWrite(client.SysExIn, ref used, GsReset);
        Assert.Equal(GsReset, BridgeSysEx.Read(host.SysExIn, 0).ToArray());

        used = 0;
        BridgeSysEx.TryWrite(host.SysExOut, ref used, XgOn);
        Assert.Equal(XgOn, BridgeSysEx.Read(client.SysExOut, 0).ToArray());

        // 音の領域は、SysEx の領域に壊されない
        host.Input(1)[255] = 0.5f;
        Assert.Equal(0.5f, client.Input(1)[255]);
    }

    // ---- VST2 ----

    static string GainPath => TestPlugins.Path("BitShiftGain.Vst2");
    static string SynthPath => TestPlugins.Path("SoundCanvasVA.Vst2");

    [Fact]
    public void VST2のイベントに_SysExが本体つきで並び_処理すると空になる()
    {
        Assert.SkipUnless(File.Exists(GainPath), "BitShiftGain64 がありません");
        using var plugin = Vst2Plugin.Load(GainPath);
        plugin.Setup(48000, 512);
        plugin.Resume();

        Assert.True(plugin.EnqueueMidi(0, 0x90, 60, 100));
        Assert.True(plugin.EnqueueSysEx(5, GsReset));
        Assert.True(plugin.EnqueueMidi(9, 0xC1, 5, 0));
        Assert.True(plugin.EnqueueSysEx(12, XgOn));

        var pending = plugin.PendingEvents();
        Assert.Equal([VstEventType.Midi, VstEventType.MidiSysEx, VstEventType.Midi, VstEventType.MidiSysEx], pending.Select(e => e.Type));
        Assert.Equal([0, 5, 9, 12], pending.Select(e => e.Offset));
        Assert.Equal(GsReset, pending[1].Data);
        Assert.Equal(XgOn, pending[3].Data);
        Assert.Equal([0x90, 60, 100], pending[0].Data.Select(b => (int)b));

        plugin.Process(256); // プラグインに渡す (MIDI を受け取らないプラグインでも、落ちない)
        Assert.Equal(0, plugin.PendingEventCount);
        Assert.True(plugin.EnqueueSysEx(0, GsReset)); // 領域が空に戻っている
    }

    [Fact]
    public void VST2は_大きさや数が上限を超えるSysExを断る()
    {
        Assert.SkipUnless(File.Exists(GainPath), "BitShiftGain64 がありません");
        using var plugin = Vst2Plugin.Load(GainPath);
        plugin.Setup(48000, 512);
        plugin.Resume();

        Assert.False(plugin.EnqueueSysEx(0, new byte[70 * 1024])); // 領域 (64 KB) に入らない
        Assert.False(plugin.EnqueueSysEx(0, []));
        for (int i = 0; i < 64; i++) Assert.True(plugin.EnqueueSysEx(0, GmOn));
        Assert.False(plugin.EnqueueSysEx(0, GmOn)); // 1 ブロックに 64 件まで
    }

    // ---- 実際の音源 (SOUND Canvas VA) ----

    static JsonObject SynthSettings() => PluginNodes.CreateSettings(
        new PluginInfo(SynthPath, "0", "SOUND Canvas VA", "", "", PluginKind.Instrument, 64, "VST2"));

    /// <summary>手順 (SysEx と短いメッセージ) を送ってから、チャンネル 2 の音を鳴らして、出力の波形を返す。</summary>
    static float[] RenderChannel2Note(params byte[][] setup)
    {
        NodeFactoryContext.SampleRate = 48000;
        using var node = new Vst2Node(SynthSettings());
        Assert.Null(node.Error);
        node.Prepare(new EngineFormat(48000, 256));
        var ctx = new ProcessContext(0, 2, 1, 0, 256) { Frames = 256, SampleRate = 48000 };

        void Run(int blocks) { for (int b = 0; b < blocks; b++) { node.Process(ctx); ctx.MidiInputs[0].Clear(); } }

        foreach (var message in setup)
        {
            ctx.MidiInputs[0].Clear();
            if (message[0] == 0xF0) ctx.MidiInputs[0].AddSysEx(0, message);
            else ctx.MidiInputs[0].Add(new MidiMessage(0, message[0], message[1], message[2]));
            Run(60); // 音源がリセットなどを処理する時間 (約 0.3 秒)
        }

        ctx.MidiInputs[0].Add(new MidiMessage(0, 0x91, 60, 100)); // チャンネル 2 のノートオン
        var samples = new List<float>();
        for (int b = 0; b < 100; b++)
        {
            node.Process(ctx);
            samples.AddRange(ctx.AudioOutputs[0].Take(256));
            ctx.MidiInputs[0].Clear();
        }
        return [.. samples];
    }

    static double Difference(float[] a, float[] b)
    {
        double diff = 0, energy = 0;
        for (int i = 0; i < Math.Min(a.Length, b.Length); i++)
        {
            diff += (a[i] - b[i]) * (a[i] - b[i]);
            energy += a[i] * a[i];
        }
        return energy == 0 ? double.PositiveInfinity : Math.Sqrt(diff / energy);
    }

    [Fact]
    public void GSの設定で_チャンネル2をリズムパートにでき_GSリセットで元に戻る()
    {
        Assert.SkipUnless(File.Exists(SynthPath), "SOUND Canvas VA がありません");
        byte[] rhythmOnPart2 = [0xF0, 0x41, 0x10, 0x42, 0x12, 0x40, 0x12, 0x15, 0x01, 0x18, 0xF7];

        var normal = RenderChannel2Note(GsReset);
        var drums = RenderChannel2Note(GsReset, rhythmOnPart2);
        var afterReset = RenderChannel2Note(GsReset, rhythmOnPart2, GsReset);

        Assert.True(normal.Max(Math.Abs) > 0.001f, "音が出ない");
        // リズムパートにすると、音が変わる (SysEx が音源に届いている)
        Assert.True(Difference(normal, drums) > 0.5, $"リズムパートの指定で音が変わらない (差 {Difference(normal, drums):F3})");
        // GS リセットで、通常の音色に戻る (リセットが音源に届いている)
        Assert.True(Difference(normal, afterReset) < 0.1, $"GS リセットで元に戻らない (差 {Difference(normal, afterReset):F3})");
    }
}
