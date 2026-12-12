// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Text.Json.Nodes;
using Tumiki.Audio.Engine;
using Tumiki.Audio.Nodes;

namespace Tumiki.Tests;

public class MidiResetNodeTests
{
    static (MidiResetNode Node, ProcessContext Context) Create()
    {
        var node = new MidiResetNode([]);
        var ctx = new ProcessContext(0, 0, 1, 1, 64) { Frames = 64, SampleRate = 48000 };
        return (node, ctx);
    }

    /// <summary>1 ブロック動かして、出たメッセージと、SysEx ならその本体を返す。</summary>
    static List<(MidiMessage Message, byte[] SysEx)> Run(MidiResetNode node, ProcessContext ctx)
    {
        ctx.MidiOutputs[0].Clear();
        node.Process(ctx);
        var output = ctx.MidiOutputs[0];
        return [.. output.Messages.ToArray().Select(m => (m, output.GetSysEx(m).ToArray()))];
    }

    static int Index(string id) => MidiResetNode.IndexOf(id);

    [Theory]
    [InlineData("gm", new byte[] { 0xF0, 0x7E, 0x7F, 0x09, 0x01, 0xF7 })]
    [InlineData("gm2", new byte[] { 0xF0, 0x7E, 0x7F, 0x09, 0x03, 0xF7 })]
    [InlineData("gs", new byte[] { 0xF0, 0x41, 0x10, 0x42, 0x12, 0x40, 0x00, 0x7F, 0x00, 0x41, 0xF7 })]
    [InlineData("mode1", new byte[] { 0xF0, 0x41, 0x10, 0x42, 0x12, 0x00, 0x00, 0x7F, 0x00, 0x01, 0xF7 })]
    [InlineData("mode2", new byte[] { 0xF0, 0x41, 0x10, 0x42, 0x12, 0x00, 0x00, 0x7F, 0x01, 0x00, 0xF7 })]
    [InlineData("xg", new byte[] { 0xF0, 0x43, 0x10, 0x4C, 0x00, 0x00, 0x7E, 0x00, 0xF7 })]
    public void 既定のデバイスIDで_選んだリセットのSysExがブロックの先頭に出る(string id, byte[] expected)
    {
        var (node, ctx) = Create();
        var index = Index(id);
        Assert.Equal(id, MidiResetNode.Kinds[index].Id);

        Assert.True(node.Send(index, MidiResetNode.Kinds[index].DefaultDeviceId));
        var sent = Run(node, ctx);

        var (message, sysEx) = Assert.Single(sent);
        Assert.True(message.IsSysEx);
        Assert.Equal(0, message.Offset);
        Assert.Equal(expected, sysEx);
        Assert.Empty(Run(node, ctx)); // 送ったものは、もう出ない
    }

    [Fact]
    public void デバイスIDを変えると_3バイト目だけが変わる()
    {
        var gs = MidiResetNode.Build(Index("gs"), 0x11);
        Assert.Equal([0xF0, 0x41, 0x11, 0x42, 0x12, 0x40, 0x00, 0x7F, 0x00, 0x41, 0xF7], gs);

        var gm = MidiResetNode.Build(Index("gm"), 0x00);
        Assert.Equal([0xF0, 0x7E, 0x00, 0x09, 0x01, 0xF7], gm);

        var (node, ctx) = Create();
        node.Send(Index("xg"), 0x12);
        Assert.Equal([0xF0, 0x43, 0x12, 0x4C, 0x00, 0x00, 0x7E, 0x00, 0xF7], Run(node, ctx)[0].SysEx);
    }

    [Theory]
    [InlineData("gs")]
    [InlineData("mode1")]
    [InlineData("mode2")]
    public void RolandのチェックサムはアドレスとデータのSumから求めた値になっている(string id)
    {
        var data = MidiResetNode.Build(Index(id), 0x10);
        // F0 41 dev 42 12 [アドレス 3 + データ 1] sum F7
        var sum = 0;
        for (int i = 5; i < data.Length - 2; i++) sum += data[i];
        Assert.Equal((128 - sum % 128) % 128, data[^2]);
    }

    [Fact]
    public void 設定のデバイスIDは種類ごとで_無いものや範囲外は既定値()
    {
        var settings = new JsonObject
        {
            ["reset"] = "gs",
            ["deviceIds"] = new JsonObject { ["gs"] = 17, ["xg"] = 200 },
        };

        Assert.Equal(Index("gs"), MidiResetNode.SelectedIndex(settings));
        Assert.Equal(0x11, MidiResetNode.DeviceIdOf(settings, Index("gs")));
        Assert.Equal(0x10, MidiResetNode.DeviceIdOf(settings, Index("xg"))); // 範囲外
        Assert.Equal(0x7F, MidiResetNode.DeviceIdOf(settings, Index("gm"))); // 項目なし
        Assert.Equal(0, MidiResetNode.SelectedIndex([])); // 既定は GM
        Assert.Equal(0, MidiResetNode.SelectedIndex(new JsonObject { ["reset"] = "unknown" }));
    }

    [Fact]
    public void 保存したファイルから読んだ設定でも_デバイスIDを読める()
    {
        var settings = (JsonObject)JsonNode.Parse("""{ "reset": "mode2", "deviceIds": { "mode2": 16, "gm": 0 } }""")!;
        Assert.Equal(Index("mode2"), MidiResetNode.SelectedIndex(settings));
        Assert.Equal(0x10, MidiResetNode.DeviceIdOf(settings, Index("mode2")));
        Assert.Equal(0x00, MidiResetNode.DeviceIdOf(settings, Index("gm")));
    }

    [Theory]
    [InlineData("7F", 0x7F)]
    [InlineData("7f", 0x7F)]
    [InlineData("0x10", 0x10)]
    [InlineData("10h", 0x10)]
    [InlineData(" 0 ", 0x00)]
    public void デバイスIDの入力は16進数で読む(string text, int expected)
    {
        Assert.True(MidiResetNode.TryParseDeviceId(text, out var id));
        Assert.Equal(expected, id);
    }

    [Theory]
    [InlineData("80")]
    [InlineData("FF")]
    [InlineData("")]
    [InlineData(null)]
    [InlineData("0x")]
    [InlineData("G1")]
    [InlineData("100")]
    public void デバイスIDの入力で_範囲外や読めないものは断る(string? text)
    {
        Assert.False(MidiResetNode.TryParseDeviceId(text, out _));
    }

    [Fact]
    public void 入力のMIDIはそのまま通り_リセットはその前に出る()
    {
        var (node, ctx) = Create();
        var input = ctx.MidiInputs[0];
        input.Clear();
        input.Add(new MidiMessage(0, 0x90, 60, 100));
        byte[] other = [0xF0, 0x7E, 0x7F, 0x06, 0x01, 0xF7];
        input.AddSysEx(5, other);
        node.Send(Index("gs"), 0x10);

        var sent = Run(node, ctx);

        Assert.Equal(3, sent.Count);
        Assert.Equal(MidiResetNode.Build(Index("gs"), 0x10), sent[0].SysEx);
        Assert.Equal(new MidiMessage(0, 0x90, 60, 100), sent[1].Message);
        Assert.Equal(5, sent[2].Message.Offset);
        Assert.Equal(other, sent[2].SysEx);
    }

    [Fact]
    public void エンジンを動かす前に_止まっている間に押した分は捨てる()
    {
        var (node, ctx) = Create();
        node.Send(Index("gm"), 0x7F);

        node.Prepare(new EngineFormat(48000, 64));

        Assert.Empty(Run(node, ctx));
    }

    [Fact]
    public void いっぱいなら捨てて_失敗を返す()
    {
        var (node, ctx) = Create();
        var accepted = Enumerable.Range(0, 40).Count(_ => node.Send(0, 0x7F));
        Assert.Equal(16, accepted);
        Assert.Equal(16, Run(node, ctx).Count);
        Assert.True(node.Send(0, 0x7F)); // 取り出したら、また入る
        Assert.False(node.Send(MidiResetNode.Kinds.Count, 0x7F)); // 知らない種類
    }

    [Theory]
    [InlineData("gm", "GM システム ON")]
    [InlineData("gm2", "GM2 システム ON")]
    [InlineData("gs", "GS リセット")]
    [InlineData("mode1", "GS システムモード: シングル (MODE-1)")]
    [InlineData("mode2", "GS システムモード: ダブル (MODE-2)")]
    [InlineData("xg", "XG システム ON")]
    public void MIDIモニターで_6種類すべてに名前が付く(string id, string name)
    {
        var index = Index(id);
        Assert.Equal(name, SysExInfo.Name(MidiResetNode.Build(index, MidiResetNode.Kinds[index].DefaultDeviceId)));
    }
}
