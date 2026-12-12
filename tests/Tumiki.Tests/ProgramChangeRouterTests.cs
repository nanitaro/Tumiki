// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Text.Json.Nodes;
using Tumiki.Audio.Engine;
using Tumiki.Plugins.Control;

namespace Tumiki.Tests;

public class ProgramChangeRouterTests
{
    sealed class FakeTarget(string format, int programCount, params int[] channelsWithParameter) : IProgramTarget
    {
        public string Format => format;
        public bool HasProgramParameter(int channel) => channelsWithParameter.Length == 0 || channelsWithParameter.Contains(channel);
        public int ProgramCount(int channel) => programCount;
    }

    static MidiMessage Pc(int channel, int program) => new(0, (byte)(0xC0 | channel), (byte)program, 0);
    static MidiMessage Cc(int channel, int cc, int value) => new(0, (byte)(0xB0 | channel), (byte)cc, (byte)value);

    static readonly FakeTarget Vst3 = new("VST3", 128);
    static readonly FakeTarget Vst2 = new("VST2", 128);

    [Fact]
    public void VST3の自動ではプログラム用パラメータを動かす()
    {
        var router = new ProgramChangeRouter();

        var d = router.Handle(Pc(0, 5), Vst3);

        Assert.Equal(ProgramAction.SetParameter, d.Action);
        Assert.Equal(5, d.Index);
        Assert.Equal(0, d.Channel);
    }

    [Fact]
    public void VST3でプログラム用パラメータのないチャンネルは捨てる()
    {
        var router = new ProgramChangeRouter();
        var target = new FakeTarget("VST3", 128, 0);  // チャンネル 1 にだけパラメータがある

        Assert.Equal(ProgramAction.SetParameter, router.Handle(Pc(0, 1), target).Action);
        Assert.Equal(ProgramAction.Swallow, router.Handle(Pc(1, 1), target).Action);
    }

    [Fact]
    public void VST2の自動ではMIDIのまま渡し_SetProgramを選ぶとeffSetProgramにする()
    {
        var router = new ProgramChangeRouter();
        Assert.Equal(ProgramAction.Forward, router.Handle(Pc(0, 7), Vst2).Action);

        router.Settings = new ProgramChangeSettings { Mode = ProgramChangeMode.SetProgram };
        var d = router.Handle(Pc(0, 7), Vst2);
        Assert.Equal(ProgramAction.SetProgram, d.Action);
        Assert.Equal(7, d.Index);
    }

    [Theory]
    [InlineData(BankMode.None, 2, 3, 5, 5)]
    [InlineData(BankMode.Msb, 2, 3, 5, 2 * 128 + 5)]
    [InlineData(BankMode.Lsb, 2, 3, 5, 3 * 128 + 5)]
    [InlineData(BankMode.MsbLsb, 2, 3, 5, (2 * 128 + 3) * 128 + 5)]
    public void バンクの足し方を選べる(BankMode mode, int msb, int lsb, int program, int expected)
    {
        Assert.Equal(expected, ProgramChangeRouter.ProgramIndex(mode, msb, lsb, program, programCount: 100_000, bankHandledByPlugin: false));
    }

    [Fact]
    public void 自動のバンクは_プログラムが128個より多く_プラグインがバンクを受け付けていなければMSBを足す()
    {
        var router = new ProgramChangeRouter();
        var big = new FakeTarget("VST3", 512);

        router.Handle(Cc(0, 0, 2), big);                     // バンク MSB = 2
        Assert.Equal(2 * 128 + 3, router.Handle(Pc(0, 3), big).Index);

        // プラグインが CC0 を受け付けた (自分でバンクを扱う) なら足さない
        router.ReportBankForwarded(0, handledByPlugin: true);
        Assert.Equal(3, router.Handle(Pc(0, 3), big).Index);

        // 128 個以下のプログラムなら足さない
        var small = new FakeTarget("VST3", 128);
        var other = new ProgramChangeRouter();
        other.Handle(Cc(0, 0, 2), small);
        Assert.Equal(3, other.Handle(Pc(0, 3), small).Index);
    }

    [Fact]
    public void バンクセレクトはチャンネルごとに覚える()
    {
        var router = new ProgramChangeRouter(new ProgramChangeSettings { BankMode = BankMode.Msb });
        var target = new FakeTarget("VST3", 100_000);

        Assert.Equal(ProgramAction.Forward, router.Handle(Cc(0, 0, 1), target).Action);
        router.Handle(Cc(1, 0, 5), target);
        router.Handle(Cc(1, 32, 9), target);

        Assert.Equal(128 + 0, router.Handle(Pc(0, 0), target).Index);
        Assert.Equal(5 * 128 + 0, router.Handle(Pc(1, 0), target).Index);
        var status = router.Snapshot();
        Assert.Equal((5, 9, 0), (status[1].Msb, status[1].Lsb, status[1].Program));
    }

    [Fact]
    public void 範囲外の番号は捨てて_状態に印を付ける()
    {
        var router = new ProgramChangeRouter(new ProgramChangeSettings { BankMode = BankMode.Msb });
        var target = new FakeTarget("VST3", 100);

        router.Handle(Cc(0, 0, 3), target);
        var d = router.Handle(Pc(0, 0), target);

        Assert.Equal(ProgramAction.Swallow, d.Action);
        Assert.True(router.Snapshot()[0].OutOfRange);
    }

    [Fact]
    public void マップに登録があれば_自動でもマップを優先し_条件のきつい行を選ぶ()
    {
        var settings = new ProgramChangeSettings
        {
            Map =
            [
                new ProgramMapEntry { Program = 10, Label = "全チャンネル" },
                new ProgramMapEntry { Channel = 2, Program = 10, Label = "ch2" },
                new ProgramMapEntry { Channel = 2, Msb = 1, Program = 10, Label = "ch2 バンク1" },
            ],
        };
        var router = new ProgramChangeRouter(settings);

        Assert.Equal("全チャンネル", router.Handle(Pc(0, 10), Vst3).Entry?.Label);
        Assert.Equal("ch2", router.Handle(Pc(1, 10), Vst3).Entry?.Label);
        router.Handle(Cc(1, 0, 1), Vst3);
        var d = router.Handle(Pc(1, 10), Vst2);
        Assert.Equal(ProgramAction.LoadMapEntry, d.Action);
        Assert.Equal("ch2 バンク1", d.Entry?.Label);
        // 登録のないプログラムは、いつもどおり
        Assert.Equal(ProgramAction.SetParameter, router.Handle(Pc(0, 11), Vst3).Action);
    }

    [Fact]
    public void 方法を選べる()
    {
        var router = new ProgramChangeRouter(new ProgramChangeSettings { Mode = ProgramChangeMode.Ignore });
        Assert.Equal(ProgramAction.Swallow, router.Handle(Pc(0, 1), Vst3).Action);

        router.Settings = new ProgramChangeSettings { Mode = ProgramChangeMode.Passthrough };
        Assert.Equal(ProgramAction.Forward, router.Handle(Pc(0, 1), Vst3).Action);

        router.Settings = new ProgramChangeSettings { Mode = ProgramChangeMode.Map };
        Assert.Equal(ProgramAction.Swallow, router.Handle(Pc(0, 1), Vst3).Action); // マップに登録がない

        router.Settings = new ProgramChangeSettings { Mode = ProgramChangeMode.Parameter, AllNotesOff = true };
        var d = router.Handle(Pc(0, 1), Vst3);
        Assert.Equal(ProgramAction.SetParameter, d.Action);
        Assert.True(d.AllNotesOff);
    }

    [Fact]
    public void プログラムチェンジとバンクセレクト以外は扱わない()
    {
        var router = new ProgramChangeRouter();
        Assert.Equal(ProgramAction.NotHandled, router.Handle(new MidiMessage(0, 0x90, 60, 100), Vst3).Action);
        Assert.Equal(ProgramAction.NotHandled, router.Handle(Cc(0, 7, 100), Vst3).Action);
        Assert.Equal(ProgramAction.NotHandled, router.Handle(new MidiMessage(0, 0xF8, 0, 0), Vst3).Action);
    }

    [Fact]
    public void 設定は保存して読み込める()
    {
        var settings = new ProgramChangeSettings
        {
            Mode = ProgramChangeMode.SetProgram,
            BankMode = BankMode.MsbLsb,
            AllNotesOff = true,
            Map = [new ProgramMapEntry { Channel = 3, Msb = 1, Lsb = 2, Program = 4, Label = "リード", State = "AQID" }],
            ChannelParameters = { [2] = 1234u },
        };
        var json = new JsonObject();
        settings.WriteTo(json);

        var back = ProgramChangeSettings.From(JsonNode.Parse(json.ToJsonString())!.AsObject());

        Assert.Equal(ProgramChangeMode.SetProgram, back.Mode);
        Assert.Equal(BankMode.MsbLsb, back.BankMode);
        Assert.True(back.AllNotesOff);
        Assert.Equal(settings.Map[0], back.Map[0]);
        Assert.Equal(1234u, back.ChannelParameters[2]);
        Assert.Equal(ProgramChangeMode.Auto, ProgramChangeSettings.From(new JsonObject()).Mode);
    }

    [Fact]
    public void MIDIラーンはチャンネルとCCでパラメータを引き_ラーン中は次のCCを覚える()
    {
        var map = new MidiLearnMap();
        map.SetBindings([new MidiLearnBinding(0, 1, "a", "A"), new MidiLearnBinding(2, 7, "b", "B"), new MidiLearnBinding(1, 3, "none", "?")],
            key => key switch { "a" => 0, "b" => 1, _ => -1 });

        Assert.Equal(0, map.Lookup(0, 1));
        Assert.Equal(0, map.Lookup(15, 1));   // 全チャンネル
        Assert.Equal(1, map.Lookup(1, 7));    // ch2 だけ
        Assert.Equal(-1, map.Lookup(0, 7));
        Assert.Equal(-1, map.Lookup(0, 3));   // 見つからないパラメータは割り当てない

        Assert.False(map.Capture(0, 20));
        map.BeginLearn("a");
        Assert.True(map.IsLearning);
        Assert.True(map.Capture(4, 20));
        Assert.False(map.IsLearning);
        Assert.True(map.TryTakeLearned(out var channel, out var cc));
        Assert.Equal((4, 20), (channel, cc));
        Assert.False(map.TryTakeLearned(out _, out _));
    }
}
