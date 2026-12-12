// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Text.Json.Nodes;
using Tumiki.Audio.Engine;
using Tumiki.Audio.Nodes;

namespace Tumiki.Tests;

public class MidiTransposeDrumTests
{
    readonly ProcessContext _context = new(0, 0, 1, 1, 256) { Frames = 256, SampleRate = 48000 };

    static MidiTransposeNode Node(int drumChannel = 10, bool skip = true) =>
        new(new JsonObject { ["semitones"] = 5, ["drumChannel"] = drumChannel, ["skipDrums"] = skip });

    static MidiMessage On(int channel, int note = 60, int offset = 0) => new(offset, (byte)(0x90 | channel), (byte)note, 100);
    static MidiMessage Cc(int channel, int controller, int value) => new(0, (byte)(0xB0 | channel), (byte)controller, (byte)value);
    static byte[] Xg(int channel, int mode) => [0xF0, 0x43, 0x10, 0x4C, 8, (byte)channel, 7, (byte)mode, 0xF7];
    static byte[] Gs(int channel, int mode)
    {
        int block = channel == 9 ? 0 : channel < 9 ? channel + 1 : channel;
        int address = 0x10 | block;
        return [0xF0, 0x41, 0x10, 0x42, 0x12, 0x40, (byte)address, 0x15, (byte)mode,
            (byte)((128 - ((0x40 + address + 0x15 + mode) & 127)) & 127), 0xF7];
    }

    MidiMessage[] Run(MidiTransposeNode node, params MidiMessage[] messages)
    {
        _context.MidiInputs[0].Clear();
        _context.MidiOutputs[0].Clear();
        foreach (var message in messages) _context.MidiInputs[0].Add(message);
        node.Process(_context);
        return _context.MidiOutputs[0].Messages.ToArray();
    }

    void SysEx(MidiTransposeNode node, byte[] data)
    {
        _context.MidiInputs[0].Clear();
        _context.MidiOutputs[0].Clear();
        _context.MidiInputs[0].AddSysEx(0, data);
        node.Process(_context);
        var message = Assert.Single(_context.MidiOutputs[0].Messages.ToArray());
        Assert.Equal(data, _context.MidiOutputs[0].GetSysEx(message).ToArray());
    }

    [Theory]
    [InlineData(1)]
    [InlineData(10)]
    [InlineData(16)]
    public void ドラムチャンネルは1から16で指定できる(int channel)
    {
        var node = Node(channel);
        Assert.Equal([On(channel - 1), On(channel == 10 ? 0 : 9, 65)],
            Run(node, On(channel - 1), On(channel == 10 ? 0 : 9)));
    }

    [Theory]
    [InlineData(120)]
    [InlineData(127)]
    public void CC0のドラムバンクを認識し_通常バンクで指定チャンネルへ戻る(int bank)
    {
        var node = Node();
        Assert.Equal(On(0), Run(node, Cc(0, 0, bank), On(0))[^1]);
        Assert.Equal(On(0, 65), Run(node, Cc(0, 0, 0), On(0))[^1]);
        Assert.Equal(On(9), Run(node, Cc(9, 0, 0), On(9))[^1]);
        Assert.Equal(On(1, 65), Run(node, Cc(1, 32, bank), On(1))[^1]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void GSとXGは後着優先で_通常音色の明示指定はバンクと既定チャンネルより優先する(bool gsFirst)
    {
        var node = Node();
        SysEx(node, gsFirst ? Gs(9, 1) : Xg(9, 1));
        Assert.Equal(On(9), Assert.Single(Run(node, On(9))));
        SysEx(node, gsFirst ? Xg(9, 0) : Gs(9, 0));
        Assert.Equal(On(9, 65), Run(node, Cc(9, 0, 127), On(9))[^1]);
        SysEx(node, gsFirst ? Gs(9, 2) : Xg(9, 5));
        Assert.Equal(On(9), Assert.Single(Run(node, On(9))));
        SysEx(node, gsFirst ? Gs(0, 1) : Xg(0, 1));
        Assert.Equal(On(0), Assert.Single(Run(node, On(0))));
    }

    [Fact]
    public void 不正なSysExは判定を変更せず通す()
    {
        var node = Node();
        var invalid = Gs(0, 1);
        invalid[9] ^= 1;
        SysEx(node, invalid);
        SysEx(node, Xg(0, 6));
        Assert.Equal(On(0, 65), Assert.Single(Run(node, On(0))));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void 発音中に判定が変わってもオフとポリプレッシャーは発音した音へ送る(bool initiallyDrum)
    {
        var node = Node();
        SysEx(node, Xg(0, initiallyDrum ? 1 : 0));
        Run(node, On(0));
        SysEx(node, Xg(0, initiallyDrum ? 0 : 1));
        byte expected = (byte)(initiallyDrum ? 60 : 65);
        Assert.Equal([new MidiMessage(0, 0xA0, expected, 80), new MidiMessage(0, 0x90, expected, 0)],
            Run(node, new(0, 0xA0, 60, 80), new(0, 0x90, 60, 0)));
    }

    [Fact]
    public void 設定変更後もオフは発音した音へ届き_範囲外で捨てた音のオフも捨てる()
    {
        var node = Node();
        Run(node, On(0), On(0, 126));
        node.TryApplySettings(new JsonObject { ["semitones"] = -12, ["channel"] = 2, ["drumChannel"] = 1 });
        Assert.Equal([new MidiMessage(0, 0x80, 65, 0)], Run(node, new(0, 0x80, 60, 0), new(0, 0x80, 126, 0)));
    }

    [Fact]
    public void 除外無効時も状態を追跡し_有効にした後の発音に適用する()
    {
        var node = Node(skip: false);
        SysEx(node, Gs(0, 1));
        Assert.Equal(On(0, 65), Run(node, On(0))[^1]);
        Assert.Equal(On(1, 65), Run(node, Cc(1, 0, 120), On(1))[^1]);
        Assert.Equal(On(9, 65), Run(node, On(9))[^1]);
        node.TryApplySettings(new JsonObject { ["semitones"] = 5 });
        Assert.Equal([On(0), On(1), On(9)], Run(node, On(0), On(1), On(9)));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void 準備時と各リセットで判定状態を初期化する(int reset)
    {
        var node = Node(16);
        SysEx(node, Gs(0, 1));
        Run(node, Cc(1, 0, 120));
        SysEx(node, Xg(15, 0));
        switch (reset)
        {
            case 0: node.Prepare(new EngineFormat(48000, 256)); break;
            case 1: SysEx(node, [0xF0, 0x7E, 0x7F, 9, 1, 0xF7]); break;
            case 2: SysEx(node, [0xF0, 0x41, 0x10, 0x42, 0x12, 0x40, 0, 0x7F, 0, 0x41, 0xF7]); break;
            case 3: SysEx(node, [0xF0, 0x43, 0x10, 0x4C, 0, 0, 0x7E, 0, 0xF7]); break;
        }
        Assert.Equal([On(0, 65), On(1, 65), On(15)], Run(node, On(0), On(1), On(15)));
    }

    [Fact]
    public void ブロック内の設定は時刻順に適用する()
    {
        var node = Node();
        var input = _context.MidiInputs[0];
        input.AddSysEx(20, Xg(0, 1));
        input.Add(On(0, offset: 30));
        input.Add(On(0, offset: 10));
        node.Process(_context);
        var output = _context.MidiOutputs[0].Messages.ToArray();
        Assert.Equal(On(0, 65, 10), output[0]);
        Assert.Equal(On(0, 60, 30), output[2]);
    }
}
