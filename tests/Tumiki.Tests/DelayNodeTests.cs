// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Text.Json.Nodes;
using Tumiki.Audio.Engine;
using Tumiki.Audio.Nodes;
using Tumiki.Core.Graph;

namespace Tumiki.Tests;

public class DelayNodeTests
{
    const int Rate = 48000;
    const int Block = 256;

    static DelayNode Create(JsonObject settings, int maxFrames = Block)
    {
        var node = new DelayNode(settings);
        node.Prepare(new EngineFormat(Rate, maxFrames));
        return node;
    }

    static JsonObject Samples(int samples, int channels = 1, int midiPorts = 1) =>
        new() { ["channels"] = channels, ["midiPorts"] = midiPorts, ["unit"] = "samples", ["delaySamples"] = samples };

    static ProcessContext Context(int channels = 1, int frames = Block, int midiPorts = 1) =>
        new(channels, channels, midiPorts, midiPorts, frames) { Frames = frames, SampleRate = Rate };

    /// <summary>音の入力 (チャンネル 0) をブロックに分けて流し、つないだ出力を返す。</summary>
    static float[] RunAudio(DelayNode node, float[] input, int frames = Block)
    {
        var ctx = Context(frames: frames);
        var output = new float[input.Length];
        for (int pos = 0; pos < input.Length; pos += frames)
        {
            input.AsSpan(pos, frames).CopyTo(ctx.AudioInputs[0]);
            ctx.MidiInputs[0].Clear();
            ctx.MidiOutputs[0].Clear();
            node.Process(ctx);
            ctx.AudioOutputs[0].AsSpan(0, frames).CopyTo(output.AsSpan(pos));
        }
        return output;
    }

    static float[] Impulse(int length, int at = 0)
    {
        var x = new float[length];
        x[at] = 1;
        return x;
    }

    /// <summary>MIDI を入れて 1 ブロック処理し、出力のメッセージを返す。</summary>
    static List<MidiMessage> RunMidi(DelayNode node, ProcessContext ctx, params MidiMessage[] input)
    {
        ctx.MidiInputs[0].Clear();
        foreach (var m in input) ctx.MidiInputs[0].Add(m);
        ctx.MidiOutputs[0].Clear();
        node.Process(ctx);
        return [.. ctx.MidiOutputs[0].Messages.ToArray()];
    }

    static MidiMessage On(int note, int offset = 0) => new(offset, 0x90, (byte)note, 100);

    static MidiMessage Off(int note, int offset = 0) => new(offset, 0x80, (byte)note, 0);

    static string[] MidiPortIds(DelayNode node, PortDirection direction) =>
        [.. node.Ports.Where(p => p.Kind == PortKind.Midi && p.Direction == direction).Select(p => p.Id)];

    [Fact]
    public void MIDIポート数の項目がなければ_1組で_IDはmidiとmidiout()
    {
        var node = new DelayNode(new JsonObject());

        Assert.Equal(["midi"], MidiPortIds(node, PortDirection.Input));
        Assert.Equal(["midiout"], MidiPortIds(node, PortDirection.Output));
        Assert.Equal("MIDI", node.Ports.First(p => p.Kind == PortKind.Midi).Name);
    }

    [Fact]
    public void MIDIポートを増やすと_2本目から番号が付き_IDは重ならない()
    {
        var node = new DelayNode(Samples(0, channels: 2, midiPorts: 3));

        Assert.Equal(["midi", "midi2", "midi3"], MidiPortIds(node, PortDirection.Input));
        Assert.Equal(["midiout", "midiout2", "midiout3"], MidiPortIds(node, PortDirection.Output));
        Assert.Equal(["MIDI 1", "MIDI 2", "MIDI 3"], node.Ports.Where(p => p.Kind == PortKind.Midi && p.Direction == PortDirection.Input).Select(p => p.Name));
        // 接続はポートの ID で指すので、入力と出力を同じ ID にすると、つながらなくなる
        Assert.Equal(node.Ports.Count, node.Ports.Select(p => p.Id).Distinct().Count());
    }

    [Fact]
    public void MIDIポート数0では_MIDIのポートがなく_音は遅れる()
    {
        var node = Create(Samples(10, midiPorts: 0));

        Assert.DoesNotContain(node.Ports, p => p.Kind == PortKind.Midi);
        var ctx = Context(midiPorts: 0);
        ctx.AudioInputs[0][0] = 1;
        node.Process(ctx);
        Assert.Equal(1f, ctx.AudioOutputs[0][10]);
    }

    [Fact]
    public void MIDIポート数を変えると_作り直しにする()
    {
        var node = Create(Samples(0, midiPorts: 2));

        Assert.True(node.TryApplySettings(Samples(10, midiPorts: 2)));
        Assert.False(node.TryApplySettings(Samples(10, midiPorts: 3)));
    }

    [Fact]
    public void MIDIはポートごとに遅れ_ほかのポートへ混ざらない()
    {
        var node = Create(Samples(300, midiPorts: 3));
        var ctx = Context(midiPorts: 3);
        byte[] gmReset = [0xF0, 0x7E, 0x7F, 0x09, 0x01, 0xF7];
        foreach (var b in ctx.MidiInputs) b.Clear();
        ctx.MidiInputs[1].Add(On(61, offset: 10));
        ctx.MidiInputs[1].AddSysEx(20, gmReset);
        ctx.MidiInputs[2].Add(On(62, offset: 0));
        foreach (var b in ctx.MidiOutputs) b.Clear();
        node.Process(ctx);
        Assert.All(ctx.MidiOutputs, b => Assert.Equal(0, b.Count));

        foreach (var b in ctx.MidiInputs) b.Clear();
        foreach (var b in ctx.MidiOutputs) b.Clear();
        node.Process(ctx);

        Assert.Equal(0, ctx.MidiOutputs[0].Count);
        var port2 = ctx.MidiOutputs[1].Messages.ToArray();
        Assert.Equal(2, port2.Length);
        Assert.Equal(On(61, offset: 10 + 300 - Block), port2[0]);
        Assert.Equal(gmReset, ctx.MidiOutputs[1].GetSysEx(port2[1]).ToArray());
        Assert.Equal([On(62, offset: 300 - Block)], ctx.MidiOutputs[2].Messages.ToArray());
    }

    [Fact]
    public void パニックで_全ポートの溜まったMIDIを捨て_それぞれのノートを止める()
    {
        var node = Create(Samples(100, midiPorts: 2));
        var ctx = Context(midiPorts: 2);
        foreach (var b in ctx.MidiInputs) b.Clear();
        ctx.MidiInputs[0].Add(On(60));
        ctx.MidiInputs[1].Add(On(70));
        ctx.MidiInputs[1].Add(On(72, offset: 200)); // 溜まったまま
        foreach (var b in ctx.MidiOutputs) b.Clear();
        node.Process(ctx);

        node.Panic();
        foreach (var b in ctx.MidiInputs) b.Clear();
        foreach (var b in ctx.MidiOutputs) b.Clear();
        node.Process(ctx);

        Assert.Equal([Off(60)], ctx.MidiOutputs[0].Messages.ToArray());
        Assert.Equal([Off(70)], ctx.MidiOutputs[1].Messages.ToArray());
    }

    // ---- 音 ----

    [Theory]
    [InlineData(0)]
    [InlineData(100)]
    [InlineData(255)]
    [InlineData(1000)] // ブロック長より長い遅れ
    public void サンプル指定の遅れのとおりに_インパルスが出る(int delay)
    {
        var node = Create(Samples(delay));

        var output = RunAudio(node, Impulse(Block * 8, at: 10));

        Assert.Equal(1f, output[10 + delay]);
        Assert.Equal(1f, output.Sum(Math.Abs));
    }

    [Fact]
    public void ms指定は_サンプルレートで換算する()
    {
        var node = Create(new JsonObject { ["channels"] = 1, ["unit"] = "ms", ["delayMs"] = 10.0 });

        var output = RunAudio(node, Impulse(Block * 4));

        Assert.Equal(1f, output[480]); // 48 kHz で 10 ms = 480 サンプル
    }

    [Fact]
    public void 単位の既定はmsで_両方の値を持っていても単位の方を使う()
    {
        var settings = new JsonObject { ["delayMs"] = 1.0, ["delaySamples"] = 1000 };
        Assert.Equal(48, DelayNode.ResolveSamples(settings, Rate));

        settings["unit"] = "samples";
        Assert.Equal(1000, DelayNode.ResolveSamples(settings, Rate));
    }

    [Fact]
    public void 遅れは10秒で切る()
    {
        Assert.Equal(Rate * 10, DelayNode.ResolveSamples(new JsonObject { ["delayMs"] = 60000.0 }, Rate));
        Assert.Equal(Rate * 10, DelayNode.ResolveSamples(Samples(Rate * 20), Rate));
    }

    [Fact]
    public void 各チャンネルを別々に遅らせる()
    {
        var node = Create(Samples(5, channels: 2));
        var ctx = Context(channels: 2);
        ctx.AudioInputs[0][0] = 1;
        ctx.AudioInputs[1][1] = 0.5f;

        node.Process(ctx);

        Assert.Equal(1f, ctx.AudioOutputs[0][5]);
        Assert.Equal(0.5f, ctx.AudioOutputs[1][6]);
        Assert.Equal(0f, ctx.AudioOutputs[0][6]);
    }

    [Fact]
    public void 遅れを変えると_値が飛ばずに混ぜて移る()
    {
        var node = Create(Samples(0));
        var dc = Enumerable.Repeat(1f, Block * 8).ToArray();
        RunAudio(node, dc[..(Block * 4)]); // 遅れ 0 で直流を流しておく

        Assert.True(node.TryApplySettings(Samples(2000)));
        var output = RunAudio(node, dc[..(Block * 4)]);

        // 新しい読み位置 (2000 サンプル前) は、まだ直流が届いていない位置なので、混ぜ終わると 0 になる。
        // ぶつ切りにすると 1 → 0 に飛ぶが、混ぜている間 (10 ms = 480 サンプル) は少しずつ下がる
        for (int i = 1; i < 480; i++) Assert.True(output[i] <= output[i - 1] && output[i - 1] - output[i] < 0.01f, $"{i}: {output[i - 1]} → {output[i]}");
        Assert.Equal(0f, output[600]);
    }

    [Fact]
    public void リングに収まらない遅れや_チャンネル数の変更は_作り直しにする()
    {
        var node = Create(Samples(100));

        Assert.True(node.TryApplySettings(Samples(Rate / 2)));
        Assert.False(node.TryApplySettings(Samples(Rate * 5)));
        Assert.False(node.TryApplySettings(Samples(100, channels: 2)));
    }

    [Fact]
    public void Prepareの前は_どんな遅れでも受け付ける()
    {
        var node = new DelayNode(Samples(100));

        Assert.True(node.TryApplySettings(Samples(Rate * 5)));
        node.Prepare(new EngineFormat(Rate, Block));
        Assert.Equal(1f, RunAudio(node, Impulse(Block * 940))[Rate * 5]); // 940 ブロックは、5 秒より少し長い
    }

    // ---- MIDI ----

    [Fact]
    public void MIDIは_遅れの分だけ後ろのブロックに出る()
    {
        var node = Create(Samples(300));
        var ctx = Context();

        var first = RunMidi(node, ctx, On(60, offset: 10));
        var second = RunMidi(node, ctx);

        Assert.Empty(first);
        Assert.Equal([On(60, offset: 10 + 300 - Block)], second);
    }

    [Fact]
    public void 遅れ0のMIDIは_そのまま通る()
    {
        var node = Create(Samples(0));

        Assert.Equal([On(60, offset: 5)], RunMidi(node, Context(), On(60, offset: 5)));
    }

    [Fact]
    public void SysExも中身ごと遅れて届く()
    {
        var node = Create(Samples(Block));
        var ctx = Context();
        byte[] gmReset = [0xF0, 0x7E, 0x7F, 0x09, 0x01, 0xF7];
        ctx.MidiInputs[0].Clear();
        ctx.MidiInputs[0].AddSysEx(3, gmReset);
        ctx.MidiOutputs[0].Clear();
        node.Process(ctx);
        Assert.Equal(0, ctx.MidiOutputs[0].Count);

        RunMidi(node, ctx);

        var m = Assert.Single(ctx.MidiOutputs[0].Messages.ToArray());
        Assert.Equal(3, m.Offset);
        Assert.Equal(gmReset, ctx.MidiOutputs[0].GetSysEx(m).ToArray());
    }

    [Fact]
    public void SysExの領域を何周しても_中身が壊れない()
    {
        var node = Create(Samples(Block));
        var ctx = Context();
        var received = new List<byte[]>();
        for (int i = 0; i < 400; i++)
        {
            var body = Enumerable.Repeat((byte)(i % 100), 300 + i % 7).ToArray();
            body[0] = 0xF0;
            body[^1] = 0xF7;
            ctx.MidiInputs[0].Clear();
            ctx.MidiInputs[0].AddSysEx(0, body);
            ctx.MidiOutputs[0].Clear();
            node.Process(ctx);
            foreach (var m in ctx.MidiOutputs[0].Messages) received.Add(ctx.MidiOutputs[0].GetSysEx(m).ToArray());
        }

        Assert.Equal(399, received.Count);
        for (int i = 0; i < received.Count; i++)
        {
            Assert.Equal(300 + i % 7, received[i].Length);
            Assert.Equal((byte)(i % 100), received[i][1]);
        }
        Assert.Equal(0, node.DroppedMidi);
    }

    [Fact]
    public void 遅れを短くしても_到着順のまま出る()
    {
        var node = Create(Samples(1000));
        var ctx = Context();
        RunMidi(node, ctx, On(60, offset: 0));
        RunMidi(node, ctx, Off(60, offset: 0));

        node.TryApplySettings(Samples(0));
        var output = RunMidi(node, ctx);

        // 詰まっていた分は、同じブロックの先頭にまとめて、順序を保って出る
        Assert.Equal([On(60), Off(60)], output);
    }

    [Fact]
    public void パニックで_溜まっていたMIDIを捨て_出したままのノートを止める()
    {
        var node = Create(Samples(100));
        var ctx = Context();
        Assert.Equal([On(60, offset: 100)], RunMidi(node, ctx, On(60), On(62, offset: 200))); // 60 は出て、62 は溜まったまま

        node.Panic();
        var output = RunMidi(node, ctx);
        var later = RunMidi(node, ctx);

        Assert.Equal([Off(60)], output);
        Assert.Empty(later);
    }

    [Fact]
    public void パニックで_溜まっていた音も捨てる()
    {
        var node = Create(Samples(1000));
        RunAudio(node, Impulse(Block));

        node.Panic();

        Assert.Equal(0f, RunAudio(node, new float[Block * 8]).Sum(Math.Abs));
    }

    [Fact]
    public void Prepareで_溜まっていたMIDIを捨てる()
    {
        var node = Create(Samples(1000));
        var ctx = Context();
        RunMidi(node, ctx, On(60));

        node.Prepare(new EngineFormat(Rate, Block));

        for (int i = 0; i < 8; i++) Assert.Empty(RunMidi(node, ctx));
    }
}
