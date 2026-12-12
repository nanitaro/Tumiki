// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Text.Json.Nodes;
using Tumiki.Audio.Engine;
using Tumiki.Audio.Nodes;

namespace Tumiki.Tests;

public class RoutingNodeTests
{
    static ProcessContext Context(IAudioNode node, int frames = 64)
    {
        int Count(Tumiki.Core.Graph.PortKind kind, Tumiki.Core.Graph.PortDirection dir) => node.Ports.Count(p => p.Kind == kind && p.Direction == dir);
        return new ProcessContext(
            Count(Tumiki.Core.Graph.PortKind.Audio, Tumiki.Core.Graph.PortDirection.Input),
            Count(Tumiki.Core.Graph.PortKind.Audio, Tumiki.Core.Graph.PortDirection.Output),
            Count(Tumiki.Core.Graph.PortKind.Midi, Tumiki.Core.Graph.PortDirection.Input),
            Count(Tumiki.Core.Graph.PortKind.Midi, Tumiki.Core.Graph.PortDirection.Output),
            frames)
        { Frames = frames, SampleRate = 48000 };
    }

    [Fact]
    public void ミキサーは入力をチャンネルごとに足してマスターのゲインを掛ける()
    {
        using var node = new MixerNode(new JsonObject { ["inputs"] = 3, ["channels"] = 2, ["gainDb"] = -6.0206 });
        var ctx = Context(node);
        Assert.Equal(6, ctx.AudioInputs.Length);
        Assert.Equal(2, ctx.AudioOutputs.Length);
        // 入力 1 の左: 0.5、入力 2 の左: 0.25、入力 3 の右: 1.0
        Array.Fill(ctx.AudioInputs[0], 0.5f);
        Array.Fill(ctx.AudioInputs[2], 0.25f);
        Array.Fill(ctx.AudioInputs[5], 1.0f);
        node.Process(ctx);
        Assert.Equal(0.375f, ctx.AudioOutputs[0][63], 3); // (0.5 + 0.25) × 0.5
        Assert.Equal(0.5f, ctx.AudioOutputs[1][63], 3);
    }

    [Fact]
    public void ミキサーは入力やチャンネルの数が変わると作り直しになる()
    {
        using var node = new MixerNode(new JsonObject { ["inputs"] = 3 });
        Assert.False(node.TryApplySettings(new JsonObject { ["inputs"] = 4 }));
        Assert.True(node.TryApplySettings(new JsonObject { ["inputs"] = 3, ["gainDb"] = -3.0 }));
    }

    [Fact]
    public void MIDIチャンネル変換は絞り込んで振り替える()
    {
        using var node = new MidiChannelNode(new JsonObject { ["from"] = 1, ["to"] = 5 });
        var ctx = Context(node);
        ctx.MidiInputs[0].Add(new MidiMessage(0, 0x90, 60, 100)); // ch1 → ch5
        ctx.MidiInputs[0].Add(new MidiMessage(1, 0x91, 61, 100)); // ch2 → 捨てる
        ctx.MidiInputs[0].Add(new MidiMessage(2, 0xF8, 0, 0));    // システムメッセージ → そのまま
        node.Process(ctx);
        var output = ctx.MidiOutputs[0].Messages.ToArray();
        Assert.Equal(2, output.Length);
        Assert.Equal(0x94, output[0].Status);
        Assert.Equal(0xF8, output[1].Status);
    }

    [Fact]
    public void MIDIチャンネル変換は_ほかのチャンネルを流すこともできる()
    {
        using var node = new MidiChannelNode(new JsonObject { ["from"] = 1, ["to"] = 5, ["passOthers"] = true });
        var ctx = Context(node);
        ctx.MidiInputs[0].Add(new MidiMessage(0, 0x91, 61, 100));
        node.Process(ctx);
        Assert.Equal(0x91, ctx.MidiOutputs[0].Messages[0].Status);
    }

    [Fact]
    public void レベルメーターは音を通してピークを記録し_読むと戻る()
    {
        using var node = new LevelMeterNode(new JsonObject { ["channels"] = 2 });
        var ctx = Context(node);
        ctx.AudioInputs[0][10] = -0.8f;
        ctx.AudioInputs[1][20] = 0.3f;
        node.Process(ctx);
        Assert.Equal(-0.8f, ctx.AudioOutputs[0][10]);
        Assert.Equal(0.8f, node.TakePeak(0), 3);
        Assert.Equal(0.3f, node.TakePeak(1), 3);
        Assert.Equal(0f, node.TakePeak(0));
    }
}
