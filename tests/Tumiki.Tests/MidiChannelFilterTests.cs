// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Text.Json.Nodes;
using Tumiki.Audio.Engine;
using Tumiki.Audio.Nodes;

namespace Tumiki.Tests;

public class MidiChannelFilterTests
{
    static ProcessContext Context() => new(0, 0, 1, 1, 256) { Frames = 256, SampleRate = 48000 };
    static JsonObject Settings(int mask, bool system = true) => new() { ["channelMask"] = mask, ["passSystem"] = system };
    static MidiMessage On(int ch, int note = 60) => new(7, (byte)(0x90 | ch), (byte)note, 100);
    static MidiMessage Off(int ch, int note = 60) => new(0, (byte)(0x80 | ch), (byte)note, 0);
    static MidiMessage Cc(int ch, byte cc, byte value) => new(0, (byte)(0xB0 | ch), cc, value);

    static MidiMessage[] Run(MidiChannelFilterNode node, ProcessContext ctx, params MidiMessage[] messages)
    {
        ctx.MidiInputs[0].Clear();
        ctx.MidiOutputs[0].Clear();
        foreach (var m in messages) ctx.MidiInputs[0].Add(m);
        node.Process(ctx);
        return ctx.MidiOutputs[0].Messages.ToArray();
    }

    [Fact]
    public void 複数チャンネルの全種類の信号を番号と時刻を保って通す()
    {
        using var node = new MidiChannelFilterNode(Settings(1 | (1 << 9) | (1 << 15)));
        var messages = Enumerable.Range(0x8, 7).SelectMany(command =>
            new[] { 0, 1, 9, 15 }.Select(ch => new MidiMessage(11, (byte)((command << 4) | ch), 60, 70))).ToArray();
        Assert.Equal(messages.Where(m => m.Channel != 1), Run(node, Context(), messages));
    }

    [Fact]
    public void 既定は全選択で空の選択はチャンネル信号を捨てる()
    {
        using var node = new MidiChannelFilterNode(new JsonObject());
        var ctx = Context();
        Assert.Equal(new[] { On(0), On(15) }, Run(node, ctx, On(0), On(15)));
        node.TryApplySettings(Settings(0));
        Assert.Equal(new[] { Off(0), Off(15) }, Run(node, ctx, On(1)));
        Assert.Empty(Run(node, ctx, On(0), On(15)));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void システムメッセージの通過は独立して設定できる(bool pass)
    {
        using var node = new MidiChannelFilterNode(Settings(0, pass));
        var ctx = Context();
        byte[] sysex = [0xF0, 0x7E, 0x7F, 9, 1, 0xF7];
        ctx.MidiInputs[0].AddSysEx(5, sysex);
        ctx.MidiInputs[0].Add(new MidiMessage(8, 0xF8, 0, 0));
        ctx.MidiInputs[0].Add(new MidiMessage(9, 0xFA, 0, 0));
        node.Process(ctx);
        var output = ctx.MidiOutputs[0];
        Assert.Equal(pass ? 3 : 0, output.Count);
        if (pass)
        {
            Assert.Equal(sysex, output.GetSysEx(output.Messages[0]).ToArray());
            Assert.Equal(5, output.Messages[0].Offset);
            Assert.Equal(0xF8, output.Messages[1].Status);
        }
    }

    [Fact]
    public void 除外時にペダルを解除し発音中のノートだけを止める()
    {
        using var node = new MidiChannelFilterNode(Settings(3));
        var ctx = Context();
        Run(node, ctx, Cc(0, 64, 127), Cc(0, 66, 127), On(0), On(0), On(0, 61), On(1));
        Run(node, ctx, new MidiMessage(1, 0x90, 61, 0));
        node.TryApplySettings(Settings(2));
        Assert.Equal(new[] { Cc(0, 64, 0), Cc(0, 66, 0), Off(0), Off(0) }, Run(node, ctx));
        Assert.Empty(Run(node, ctx));
        Assert.Equal(new[] { Off(1) }, Run(node, ctx, Off(1)));
    }

    [Fact]
    public void ノートオフ済みでもペダルで保持中の音は除外時に止める()
    {
        using var node = new MidiChannelFilterNode(Settings(1));
        var ctx = Context();
        Run(node, ctx, Cc(0, 64, 127), On(0));
        Run(node, ctx, Off(0));
        node.TryApplySettings(Settings(0));
        Assert.Equal(new[] { Cc(0, 64, 0) }, Run(node, ctx));
    }

    [Fact]
    public void 消音が容量を超えたら次のブロックへ持ち越す()
    {
        using var node = new MidiChannelFilterNode(Settings(0xFFFF));
        var ctx = Context();
        for (int ch = 0; ch < 16; ch++)
            Run(node, ctx, Enumerable.Range(0, 128).Select(note => On(ch, note)).ToArray());
        node.TryApplySettings(Settings(0));
        var first = Run(node, ctx);
        var second = Run(node, ctx);
        Assert.Equal(1024, first.Length);
        Assert.Equal(1024, second.Length);
        Assert.Equal(2048, first.Concat(second).Distinct().Count());
        Assert.All(first.Concat(second), m => Assert.Equal(0x80, m.Command));
        Assert.Empty(Run(node, ctx));
    }

    [Fact]
    public void 再選択で過去の音を再発音せずPrepareで追跡を初期化する()
    {
        using var node = new MidiChannelFilterNode(Settings(1));
        var ctx = Context();
        Run(node, ctx, On(0));
        node.TryApplySettings(Settings(0));
        Assert.Single(Run(node, ctx));
        node.TryApplySettings(Settings(1));
        Assert.Empty(Run(node, ctx));
        Run(node, ctx, On(0));
        node.Prepare(new EngineFormat(48000, 256));
        node.TryApplySettings(Settings(0));
        Assert.Empty(Run(node, ctx));
    }

    [Fact]
    public void 保存した設定をレジストリから復元できる()
    {
        var settings = JsonNode.Parse(Settings(1 << 15, false).ToJsonString())!.AsObject();
        var type = NodeRegistry.Find(MidiChannelFilterNode.TypeId);
        Assert.NotNull(type);
        using var node = Assert.IsType<MidiChannelFilterNode>(type.Create(settings));
        Assert.Equal(new[] { On(15) }, Run(node, Context(), On(0), On(15), new MidiMessage(0, 0xF8, 0, 0)));
    }
}
