// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Text.Json.Nodes;
using Tumiki.Audio.Engine;
using Tumiki.Audio.Nodes;

namespace Tumiki.Tests;

public class MidiMonitorTests
{
    [Fact]
    public void 通ったメッセージを記録し_そのまま出力へ流す()
    {
        using var node = new MidiMonitorNode(new JsonObject());
        var ctx = new ProcessContext(0, 0, 1, 1, 64) { Frames = 64, SampleRate = 48000 };
        ctx.MidiInputs[0].Add(new MidiMessage(0, 0xB0, 0, 2));
        ctx.MidiInputs[0].Add(new MidiMessage(5, 0xC0, 9, 0));

        node.Process(ctx);

        Assert.Equal(2, ctx.MidiOutputs[0].Count);
        var recent = node.Recent(10);
        Assert.Equal(2, recent.Count);
        Assert.Equal(0xC0, recent[0].Message.Status);       // 新しいものから
        Assert.Contains("プログラムチェンジ 9", recent[0].Describe());
        Assert.Contains("バンク MSB", recent[1].Describe());
    }

    [Fact]
    public void 容量を超えたら古いものから消える()
    {
        using var node = new MidiMonitorNode(new JsonObject());
        var ctx = new ProcessContext(0, 0, 1, 1, 64) { Frames = 64, SampleRate = 48000 };
        for (int block = 0; block < 4; block++)
        {
            ctx.MidiInputs[0].Clear();
            ctx.MidiOutputs[0].Clear();
            for (int i = 0; i < 100; i++) ctx.MidiInputs[0].Add(new MidiMessage(0, 0x90, (byte)(i % 128), 100));
            node.Process(ctx);
        }

        Assert.Equal(400, node.TotalCount);
        var recent = node.Recent(1000);
        Assert.Equal(256, recent.Count);
        Assert.Equal(400, recent[0].Sequence);
        Assert.Equal(145, recent[^1].Sequence);
    }

    [Theory]
    [InlineData(0x90, 60, 100, "ch1 ノートオン C4(60) 100")]
    [InlineData(0x91, 61, 0, "ch2 ノートオフ C#4(61)")]
    [InlineData(0xB0, 32, 1, "ch1 CC32 = 1 (バンク LSB)")]
    [InlineData(0xEF, 0, 64, "ch16 ピッチベンド 0")]
    public void メッセージを読める形にする(int status, int d1, int d2, string expected)
    {
        Assert.Equal(expected, new MonitoredMidi(1, new MidiMessage(0, (byte)status, (byte)d1, (byte)d2), 0).Describe());
    }
}
