// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Text.Json.Nodes;
using Tumiki.Audio.Engine;
using Tumiki.Audio.Nodes;
using Tumiki.Audio.Session;

namespace Tumiki.Tests;

public class MidiMonitorStateTests
{
    static ProcessContext Context() => new(0, 0, 1, 1, 64) { Frames = 64, SampleRate = 48000 };
    static MidiMessage Message(int status, int key, int value = 0) => new(0, (byte)status, (byte)key, (byte)value);

    static MidiMonitorState Read(MidiMonitorNode node)
    {
        var state = new MidiMonitorState();
        Assert.True(node.TryReadState(state));
        return state;
    }

    static void Send(MidiMonitorNode node, params MidiMessage[] messages)
    {
        var ctx = Context();
        foreach (var message in messages) ctx.MidiInputs[0].Add(message);
        node.Process(ctx);
        Assert.Equal(messages, ctx.MidiOutputs[0].Messages.ToArray());
    }

    [Fact]
    public void 初期状態は未受信で_全16chを独立して追跡する()
    {
        using var node = new MidiMonitorNode(new JsonObject());
        var initial = Read(node);
        Assert.Null(initial.Mode);
        Assert.All(initial.Channels, ch =>
        {
            Assert.Equal(-1, ch.Program);
            Assert.Equal(-1, ch.PitchBend);
            Assert.All(ch.Controllers, cc => Assert.Equal(-1, cc));
            Assert.Null(ch.Percussion);
        });
        for (int i = 0; i < 16; i++)
            Send(node, Message(0x90 | i, 48 + i, 80 + i), Message(0xc0 | i, i), Message(0xb0 | i, 7, 90 + i),
                Message(0xe0 | i, i, 64), Message(0xd0 | i, 30 + i), Message(0xa0 | i, 48 + i, 50 + i));
        var state = Read(node);
        for (int i = 0; i < 16; i++)
        {
            var ch = state.Channels[i];
            Assert.Equal(i, ch.Program);
            Assert.Equal(8192 + i, ch.PitchBend);
            Assert.Equal(90 + i, ch.Controllers[7]);
            Assert.Equal(80 + i, ch.Velocity);
            Assert.Equal(30 + i, ch.Pressure);
            Assert.Equal(50 + i, ch.PolyPressure[48 + i]);
            Assert.Equal(1, ch.Held[48 + i]);
            Assert.Equal(1, ch.Held.Sum());
            Assert.True(ch.LastActivity > 0);
        }
        Assert.All(initial.Channels, ch => Assert.Equal(-1, ch.Program)); // 読み取り結果は独立
    }

    [Fact]
    public void ログの上書きに関係なく_ノートオフを反映する()
    {
        using var node = new MidiMonitorNode(new JsonObject());
        Send(node, Message(0x90, 60, 100));
        var ctx = Context();
        ctx.MidiInputs[0].Add(Message(0x80, 60));
        for (int i = 0; i < 600; i++) ctx.MidiInputs[0].Add(Message(0xb0, 1, i % 128));
        node.Process(ctx);
        Assert.Equal(601, ctx.MidiOutputs[0].Count);
        Assert.Equal(256, node.Recent(1000).Count);
        Assert.Equal(0, Read(node).Channels[0].Held[60]);
        Assert.False(Read(node).Channels[0].Sustained[60]);
    }

    [Fact]
    public void 重複ノートとサステインを追跡し_ベロシティ0もノートオフにする()
    {
        using var node = new MidiMonitorNode(new JsonObject());
        Send(node, Message(0xb0, 64, 127), Message(0x90, 60, 90), Message(0x90, 60, 100), Message(0x90, 60));
        var ch = Read(node).Channels[0];
        Assert.Equal(1, ch.Held[60]);
        Assert.True(ch.Sustained[60]);
        Send(node, Message(0xb0, 64, 0));
        ch = Read(node).Channels[0];
        Assert.Equal(1, ch.Held[60]);
        Assert.False(ch.Sustained[60]);
        Send(node, Message(0x80, 60), Message(0x80, 60));
        Assert.Equal(0, Read(node).Channels[0].Held[60]);
    }

    [Fact]
    public void オールノートオフはペダルを尊重し_オールサウンドオフは即座に消す()
    {
        using var node = new MidiMonitorNode(new JsonObject());
        Send(node, Message(0xb0, 64, 127), Message(0x90, 60, 100), Message(0xb0, 123));
        var ch = Read(node).Channels[0];
        Assert.Equal(0, ch.Held[60]);
        Assert.True(ch.Sustained[60]);
        Send(node, Message(0x90, 61, 100), Message(0xb0, 120));
        ch = Read(node).Channels[0];
        Assert.All(ch.Held, count => Assert.Equal(0, count));
        Assert.All(ch.Sustained, held => Assert.False(held));
        Assert.Equal(127, ch.Controllers[64]);
    }

    [Fact]
    public void コントローラーリセットは押鍵と音色と音量を維持してペダルとベンドを戻す()
    {
        using var node = new MidiMonitorNode(new JsonObject());
        Send(node, Message(0xc0, 5), Message(0xb0, 0, 2), Message(0xb0, 7, 80), Message(0xb0, 10, 12),
            Message(0xb0, 91, 50), Message(0xb0, 1, 127), Message(0xb0, 11, 50), Message(0xe0, 0, 80),
            Message(0xb0, 64, 127), Message(0x90, 60, 100), Message(0x80, 60), Message(0x90, 61, 100));
        Send(node, Message(0xb0, 121));
        var ch = Read(node).Channels[0];
        Assert.Equal(5, ch.Program);
        Assert.Equal(2, ch.Controllers[0]);
        Assert.Equal(80, ch.Controllers[7]);
        Assert.Equal(12, ch.Controllers[10]);
        Assert.Equal(50, ch.Controllers[91]);
        Assert.Equal(0, ch.Controllers[1]);
        Assert.Equal(127, ch.Controllers[11]);
        Assert.Equal(0, ch.Controllers[64]);
        Assert.Equal(8192, ch.PitchBend);
        Assert.False(ch.Sustained[60]);
        Assert.Equal(1, ch.Held[61]);
    }

    [Theory]
    [InlineData("GM", new byte[] { 0xf0, 0x7e, 0x7f, 9, 1, 0xf7 })]
    [InlineData("GM2", new byte[] { 0xf0, 0x7e, 0x7f, 9, 3, 0xf7 })]
    [InlineData("GS", new byte[] { 0xf0, 0x41, 0x10, 0x42, 0x12, 0x40, 0, 0x7f, 0, 0x41, 0xf7 })]
    [InlineData("XG", new byte[] { 0xf0, 0x43, 0x10, 0x4c, 0, 0, 0x7e, 0, 0xf7 })]
    public void リセットSysExで全chを初期化し_本体をそのまま通す(string mode, byte[] reset)
    {
        using var node = new MidiMonitorNode(new JsonObject());
        Send(node, Message(0x9f, 60, 100), Message(0xcf, 100));
        var ctx = Context();
        ctx.MidiInputs[0].AddSysEx(7, reset);
        node.Process(ctx);
        Assert.Equal(reset, ctx.MidiOutputs[0].GetSysEx(ctx.MidiOutputs[0].Messages[0]).ToArray());
        var state = Read(node);
        Assert.Equal(mode, state.Mode);
        Assert.All(state.Channels, ch =>
        {
            Assert.Equal(0, ch.Program);
            Assert.Equal(0, ch.Held.Sum());
            Assert.Equal(8192, ch.PitchBend);
        });
        Assert.True(state.Channels[9].Percussion);
        Assert.False(state.Channels[0].Percussion);
    }

    [Fact]
    public void XGパート指定を反映し_不正なリセットSysExを無視する()
    {
        using var node = new MidiMonitorNode(new JsonObject());
        Send(node, Message(0x90, 60, 100));
        var ctx = Context();
        ctx.MidiInputs[0].AddSysEx(0, [0xf0, 0x43, 0x10, 0x4c, 8, 0, 7, 1, 0xf7]);
        ctx.MidiInputs[0].AddSysEx(0, [0xf0, 0x41, 0x10, 0x42, 0x12, 0x40, 0, 0x7f, 0, 0x42, 0xf7]);
        node.Process(ctx);
        var state = Read(node);
        Assert.True(state.Channels[0].Percussion);
        Assert.Equal(1, state.Channels[0].Held[60]);
        Assert.Null(state.Mode);
    }

    [Fact]
    public void 表示設定を変えても同じノードと観測状態を維持する()
    {
        using var session = new GraphSession();
        var model = session.AddNode(MidiMonitorNode.TypeId, 0, 0);
        var node = (MidiMonitorNode)session.GetNode(model.Id)!;
        Send(node, Message(0x90, 60, 100));
        session.UpdateNodeSettings(model.Id, new JsonObject { ["showLog"] = false });
        Assert.Same(node, session.GetNode(model.Id));
        Assert.Equal(1, node.TotalCount);
        Assert.Equal(1, Read(node).Channels[0].Held[60]);
    }

    [Fact]
    public async Task 並行読み取りではブロック途中の状態を公開しない()
    {
        using var node = new MidiMonitorNode(new JsonObject());
        using var started = new ManualResetEventSlim();
        var cancellation = TestContext.Current.CancellationToken;
        var writer = Task.Run(() =>
        {
            var ctx = Context();
            started.Set();
            for (int block = 0; block < 5000; block++)
            {
                cancellation.ThrowIfCancellationRequested();
                ctx.MidiInputs[0].Clear();
                ctx.MidiOutputs[0].Clear();
                for (int ch = 0; ch < 16; ch++) ctx.MidiInputs[0].Add(Message(0xb0 | ch, 7, block % 128));
                node.Process(ctx);
            }
        }, cancellation);
        started.Wait(cancellation);
        var state = new MidiMonitorState();
        do
        {
            if (node.TryReadState(state))
                Assert.All(state.Channels, ch => Assert.Equal(state.Channels[0].Controllers[7], ch.Controllers[7]));
        } while (!writer.IsCompleted);
        await writer;
        Assert.True(node.TryReadState(state));
        Assert.All(state.Channels, ch => Assert.Equal(4999 % 128, ch.Controllers[7]));
    }
}
