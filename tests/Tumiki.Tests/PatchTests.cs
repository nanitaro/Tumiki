// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Text.Json.Nodes;
using Tumiki.Audio.Engine;
using Tumiki.Audio.Nodes;
using Tumiki.Audio.Session;
using Tumiki.Core.Devices;
using Tumiki.Core.Project;

namespace Tumiki.Tests;

public class PatchTests
{
    [Fact]
    public void 最初のパッチを加えると_今のグラフがパッチ1になり_写しのパッチ2に切り替わる()
    {
        using var session = new GraphSession();
        session.AddNode(TestToneNode.TypeId, 0, 0);

        var index = session.AddPatch();

        Assert.Equal(2, session.Patches.Count);
        Assert.Equal(1, index);
        Assert.Equal(1, session.CurrentPatch);
        Assert.Equal("パッチ 1", session.Patches[0].Name);
        Assert.Single(session.Patches[1].Nodes);
    }

    [Fact]
    public void パッチを切り替えると_それぞれのグラフと設定が保たれる()
    {
        using var session = new GraphSession();
        var tone = session.AddNode(TestToneNode.TypeId, 0, 0);
        session.AddPatch();                                  // パッチ 2 (今) = テスト信号だけ
        session.AddNode(GainNode.TypeId, 100, 0, new JsonObject { ["gainDb"] = -6.0 });
        session.UpdateNodeSettings(tone.Id, new JsonObject { ["frequency"] = 880.0 });

        session.SwitchPatch(0);                              // パッチ 1 = テスト信号 (440 Hz) だけ
        Assert.Single(session.Graph.Nodes);
        Assert.Equal(440, NodeSettings.GetDouble(session.Graph.Nodes[0].Settings, "frequency", 440));

        session.SwitchPatch(1);                              // パッチ 2 = テスト信号 (880 Hz) + ゲイン
        Assert.Equal(2, session.Graph.Nodes.Count);
        Assert.Equal(880, NodeSettings.GetDouble(session.Graph.FindNode(tone.Id)!.Settings, "frequency", 0));
    }

    [Fact]
    public void パッチを消すと隣に切り替わり_最後の1つを消すとパッチを使わない状態に戻る()
    {
        using var session = new GraphSession();
        session.AddNode(TestToneNode.TypeId, 0, 0);
        session.AddPatch();
        session.AddPatch();                                  // パッチ 1, 2, 3 (今は 3)

        session.RemovePatch(2);
        Assert.Equal(2, session.Patches.Count);
        Assert.Equal(1, session.CurrentPatch);

        session.RemovePatch(0);
        Assert.Equal(0, session.CurrentPatch);
        session.RemovePatch(0);
        Assert.Empty(session.Patches);
        Assert.Equal(-1, session.CurrentPatch);
        Assert.Single(session.Graph.Nodes);                  // グラフは残る
    }

    [Fact]
    public void パッチと切り替えの設定は保存して読み込める()
    {
        using var session = new GraphSession();
        session.AddNode(TestToneNode.TypeId, 0, 0);
        session.AddPatch("リード");
        session.AddNode(GainNode.TypeId, 100, 0);
        var device = new MidiDeviceRef(MidiApi.WinMM, "loopMIDI Port", "loopMIDI Port");
        session.SetPatchSwitch(new PatchSwitchSettings { Enabled = true, Device = device, Channel = 16 });

        var json = session.Save().ToJson();
        using var loaded = new GraphSession();
        Assert.Empty(loaded.Load(ProjectDocument.FromJson(json)));

        Assert.Equal(2, loaded.Patches.Count);
        Assert.Equal("リード", loaded.Patches[1].Name);
        Assert.Equal(1, loaded.CurrentPatch);
        Assert.Equal(2, loaded.Graph.Nodes.Count);           // 今のパッチのグラフ (保存時に書き戻されている)
        Assert.Equal(2, loaded.Patches[1].Nodes.Count);
        Assert.True(loaded.PatchSwitch.Enabled);
        Assert.Equal(device, loaded.PatchSwitch.Device);
        Assert.Equal(16, loaded.PatchSwitch.Channel);

        loaded.SwitchPatch(0);
        Assert.Single(loaded.Graph.Nodes);
    }

    [Fact]
    public void パッチの切り替えはMIDIのプログラムチェンジを見張って番号を覚える()
    {
        var buffer = new MidiBuffer();
        var tap = new PatchSwitchTap(buffer, channel: 2);

        buffer.Add(new MidiMessage(0, 0xC0, 5, 0));          // ch1: 対象外
        tap.AfterBlock(64, TransportState.Default);
        Assert.Equal(-1, tap.TakeRequest());

        buffer.Add(new MidiMessage(3, 0xC1, 7, 0));          // ch2
        buffer.Add(new MidiMessage(9, 0xC1, 8, 0));          // 同じブロックで後のものが勝つ
        tap.AfterBlock(64, TransportState.Default);
        Assert.Equal(8, tap.TakeRequest());
        Assert.Equal(-1, tap.TakeRequest());                 // 取り出したら消える

        var all = new PatchSwitchTap(buffer, channel: 0);
        all.AfterBlock(64, TransportState.Default);
        Assert.Equal(8, all.TakeRequest());
    }

    [Fact]
    public void パッチを切り替えても_同じ設定のノードは作り直さず_違うものだけ作り直す()
    {
        using var session = new GraphSession();
        var same = session.AddNode(GainNode.TypeId, 0, 0, new JsonObject { ["gainDb"] = -6.0 });
        var changed = session.AddNode(GainNode.TypeId, 0, 100, new JsonObject { ["gainDb"] = -3.0 });
        session.AddPatch();                                  // パッチ 2 (今) = 写し
        session.UpdateNodeSettings(changed.Id, new JsonObject { ["gainDb"] = -12.0 });
        var onlyHere = session.AddNode(TestToneNode.TypeId, 200, 0);

        var sameInPatch2 = session.GetNode(same.Id);
        var changedInPatch2 = session.GetNode(changed.Id);
        session.SwitchPatch(0);

        Assert.Same(sameInPatch2, session.GetNode(same.Id));         // 同じ設定: 使い回す
        Assert.NotSame(changedInPatch2, session.GetNode(changed.Id)); // 設定が違う: 作り直す
        Assert.Null(session.GetNode(onlyHere.Id));                   // 片方にしかない: 消える
    }

    [Fact]
    public void 使い回したノードも_位置と名前は移った先のパッチのとおりになる()
    {
        using var session = new GraphSession();
        var gain = session.AddNode(GainNode.TypeId, 10, 20);
        session.AddPatch();
        session.SetNodePosition(gain.Id, 300, 400);

        var instance = session.GetNode(gain.Id);
        session.SwitchPatch(0);

        Assert.Same(instance, session.GetNode(gain.Id));
        var model = session.Graph.FindNode(gain.Id)!;
        Assert.Equal(10, model.X);
        Assert.Equal(20, model.Y);
    }

    [Fact]
    public void 切り替えのフェードの長さは既定が30で_保存して読み込める()
    {
        Assert.Equal(30, new PatchSwitchSettings().FadeMs);

        using var session = new GraphSession();
        session.AddNode(TestToneNode.TypeId, 0, 0);
        session.SetPatchSwitch(new PatchSwitchSettings { FadeMs = 80 });
        var json = session.Save().ToJson();
        using var loaded = new GraphSession();
        loaded.Load(ProjectDocument.FromJson(json));
        Assert.Equal(80, loaded.PatchSwitch.FadeMs);
    }

    [Fact]
    public void 出力のゲインは_目標へ向かってブロックごとに連続して変わる()
    {
        var ramp = new OutputGainRamp();
        Assert.False(ramp.Next(100, 1000, out _, out _));            // 何もしていなければ、掛けない

        ramp.FadeTo(0f, 400);                                        // 1000 Hz で 400 標本かけて 0 へ
        var previous = 1f;
        for (var i = 0; i < 4; i++)
        {
            Assert.True(ramp.Next(100, 1000, out var from, out var to));
            Assert.Equal(previous, from, 4);                         // 前のブロックの終わりから続く
            Assert.True(to < from);
            previous = to;
        }
        Assert.Equal(0f, previous, 4);
        Assert.True(ramp.Next(100, 1000, out var held, out var heldTo));
        Assert.Equal(0f, held);                                      // 0 のあいだは無音を掛け続ける
        Assert.Equal(0f, heldTo);

        ramp.FadeTo(1f, 200);
        Assert.True(ramp.Next(100, 1000, out _, out var half));
        Assert.Equal(0.5f, half, 3);
        Assert.True(ramp.Next(100, 1000, out _, out var full));
        Assert.Equal(1f, full);
        Assert.False(ramp.Next(100, 1000, out _, out _));            // 1 に戻りきったら、何も掛けない
    }

    [Fact]
    public async Task 切り替えの手順は_動作中ならフェードアウトして切り替え_フェードインする()
    {
        var log = new List<string>();
        var coordinator = new PatchSwitchCoordinator(() => true, () => 30, (t, ms) => log.Add($"fade {t} {ms}"), i => log.Add($"switch {i}"), ms => { log.Add($"wait {ms}"); return Task.CompletedTask; });

        await coordinator.SwitchAsync(2);

        Assert.Equal(["fade 0 30", "wait 40", "switch 2", "fade 1 30"], log);
        Assert.False(coordinator.IsSwitching);
    }

    [Fact]
    public async Task 切り替えの手順は_止まっているときやフェード0のときは待たずに切り替える()
    {
        var log = new List<string>();
        var stopped = new PatchSwitchCoordinator(() => false, () => 30, (t, ms) => log.Add("fade"), i => log.Add($"switch {i}"), ms => Task.CompletedTask);
        await stopped.SwitchAsync(1);
        var noFade = new PatchSwitchCoordinator(() => true, () => 0, (t, ms) => log.Add("fade"), i => log.Add($"switch {i}"), ms => Task.CompletedTask);
        await noFade.SwitchAsync(3);

        Assert.Equal(["switch 1", "switch 3"], log);
    }

    [Fact]
    public async Task 切り替えの途中の頼みは_最後の1つだけが順番に行われる()
    {
        var log = new List<string>();
        var gate = new TaskCompletionSource();
        PatchSwitchCoordinator? coordinator = null;
        coordinator = new PatchSwitchCoordinator(() => true, () => 10, (t, ms) => { }, i => log.Add($"switch {i}"), ms => gate.Task);

        var first = coordinator.SwitchAsync(1);                      // フェードの待ちで止まる
        Assert.True(coordinator.IsSwitching);
        await coordinator.SwitchAsync(2);                            // 待たされる (すぐ戻る)
        await coordinator.SwitchAsync(3);                            // 2 は捨てられ、3 だけが残る
        Assert.Empty(log);

        gate.SetResult();
        await first;

        Assert.Equal(["switch 1", "switch 3"], log);
        Assert.False(coordinator.IsSwitching);
    }

    [Fact]
    public async Task 切り替えに失敗しても_出力は無音のままにならない()
    {
        var fades = new List<float>();
        var coordinator = new PatchSwitchCoordinator(() => true, () => 10, (t, ms) => fades.Add(t), i => throw new InvalidOperationException(), ms => Task.CompletedTask);

        await Assert.ThrowsAsync<InvalidOperationException>(() => coordinator.SwitchAsync(0));

        Assert.Equal([0f, 1f], fades);
        Assert.False(coordinator.IsSwitching);
    }
}