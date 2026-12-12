// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Text.Json.Nodes;
using Tumiki.Audio.Engine;
using Tumiki.Audio.Nodes;

namespace Tumiki.Tests;

public class KeyboardNodeTests
{
    static (KeyboardNode Node, ProcessContext Context) Create(int channel = 1)
    {
        var node = new KeyboardNode(new JsonObject { ["channel"] = channel });
        var ctx = new ProcessContext(0, 0, 0, 1, 64) { Frames = 64, SampleRate = 48000 };
        return (node, ctx);
    }

    static List<MidiMessage> Run(KeyboardNode node, ProcessContext ctx)
    {
        ctx.MidiOutputs[0].Clear();
        node.Process(ctx);
        return [.. ctx.MidiOutputs[0].Messages.ToArray()];
    }

    [Fact]
    public void 送ったメッセージは_次のブロックの先頭で順に出る()
    {
        var (node, ctx) = Create();
        node.Send(0x90, 60, 100);
        node.Send(0x80, 60, 0);

        var sent = Run(node, ctx);

        Assert.Equal([new MidiMessage(0, 0x90, 60, 100), new MidiMessage(0, 0x80, 60, 0)], sent);
        Assert.Empty(Run(node, ctx)); // 出したものは、もう出ない
    }

    [Fact]
    public void いっぱいなら捨てて_失敗を返す()
    {
        var (node, ctx) = Create();
        var accepted = Enumerable.Range(0, 300).Count(i => node.Send(0x90, (byte)(i % 128), 100));
        Assert.Equal(256, accepted);
        Assert.Equal(256, Run(node, ctx).Count);
        Assert.True(node.Send(0x90, 1, 1)); // 取り出したら、また入る
    }

    [Fact]
    public void エンジンを動かす前に_止まっている間に弾いた分は捨てる()
    {
        var (node, ctx) = Create();
        node.Send(0x90, 60, 100);

        node.Prepare(new EngineFormat(48000, 64));

        Assert.Empty(Run(node, ctx));
    }

    [Fact]
    public void パニックで_弾いているチャンネルの音を止める()
    {
        var (node, ctx) = Create(channel: 3);

        node.Panic();

        Assert.Equal([new MidiMessage(0, 0xB2, 123, 0), new MidiMessage(0, 0xB2, 120, 0)], Run(node, ctx));
    }
}
