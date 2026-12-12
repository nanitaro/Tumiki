// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Text.Json.Nodes;
using Tumiki.Audio.Control;
using Tumiki.Audio.Nodes;
using Tumiki.Audio.Session;
using Tumiki.Core.Project;

namespace Tumiki.Tests;

/// <summary>セットリスト画面を支える部分 (次へ / 前へ、並べ替え、メモ、端の動き)。画面そのものは、画面で確かめる。</summary>
public sealed class SetlistTests
{
    // ---- 移り先の決め方 ----

    [Theory]
    [InlineData(2, 1, 3, 2)]     // 最後の次へ: そこで止まる
    [InlineData(0, -1, 3, 0)]    // 最初の前へ: そこで止まる
    [InlineData(0, 1, 3, 1)]
    [InlineData(2, -1, 3, 1)]
    [InlineData(0, 3, 3, 2)]     // 複数歩も、端で止まる
    [InlineData(1, -5, 3, 0)]
    [InlineData(0, 1, 1, 0)]     // パッチが 1 つだけ
    public void 端で止まる設定では_範囲の中に収める(int current, int steps, int count, int expected) =>
        Assert.Equal(expected, PatchStepper.Resolve(current, steps, count, wrap: false));

    [Theory]
    [InlineData(2, 1, 3, 0)]     // 最後の次へ: 最初へ回る
    [InlineData(0, -1, 3, 2)]    // 最初の前へ: 最後へ回る
    [InlineData(0, 4, 3, 1)]     // 複数歩
    [InlineData(1, -5, 3, 2)]    // 負の数でも、範囲に収まる
    [InlineData(0, 1, 1, 0)]
    public void 回る設定では_反対の端へ移る(int current, int steps, int count, int expected) =>
        Assert.Equal(expected, PatchStepper.Resolve(current, steps, count, wrap: true));

    [Fact]
    public void パッチがなければ_移り先もない_今の番号が範囲の外でも収めてから進む()
    {
        Assert.Equal(-1, PatchStepper.Resolve(-1, 1, 0, wrap: false));
        Assert.Equal(-1, PatchStepper.Resolve(0, 1, 0, wrap: true));
        Assert.Equal(1, PatchStepper.Resolve(-1, 1, 3, wrap: false)); // まだパッチを使っていない (-1) → 0 番として進む
    }

    // ---- 並べ替え ----

    static GraphSession SessionWithPatches(int count, out Guid[] gainIds)
    {
        var session = new GraphSession();
        var ids = new List<Guid>();
        // パッチごとに、ゲインの値が違うノードを 1 つ持つ (どのパッチかを見分けるため。同じ ID のノードで、設定だけが違う)
        var gain = session.AddNode(GainNode.TypeId, 0, 0, new JsonObject { ["gainDb"] = 0.0 });
        ids.Add(gain.Id);
        for (var i = 1; i < count; i++)
        {
            session.AddPatch($"曲 {i + 1}");
            session.UpdateNodeSettings(gain.Id, new JsonObject { ["gainDb"] = -3.0 * i });
        }
        session.Patches[0].Name = "曲 1";
        gainIds = [.. ids];
        return session;
    }

    static string Names(GraphSession session) => string.Join(",", session.Patches.Select(p => p.Name));

    [Fact]
    public void 並べ替えると順番が変わり_今のパッチに付いて行く()
    {
        using var session = SessionWithPatches(4, out _);   // 曲 1〜4。今は 4 番目 (番号 3)
        Assert.Equal(3, session.CurrentPatch);

        session.MovePatch(3, 0);                            // 今のパッチを先頭へ
        Assert.Equal("曲 4,曲 1,曲 2,曲 3", Names(session));
        Assert.Equal(0, session.CurrentPatch);

        session.MovePatch(1, 3);                            // 今より後ろのものを、さらに後ろへ: 今の番号は変わらない
        Assert.Equal("曲 4,曲 2,曲 3,曲 1", Names(session));
        Assert.Equal(0, session.CurrentPatch);

        session.MovePatch(3, 0);                            // 後ろから、今より前へ: 今の番号が 1 つ後ろにずれる
        Assert.Equal("曲 1,曲 4,曲 2,曲 3", Names(session));
        Assert.Equal(1, session.CurrentPatch);

        session.MovePatch(0, 2);                            // 今より前のものを、今より後ろへ: 今の番号が 1 つ前にずれる
        Assert.Equal("曲 4,曲 2,曲 1,曲 3", Names(session));
        Assert.Equal(0, session.CurrentPatch);
    }

    [Fact]
    public void 範囲の外や同じ位置の並べ替えは_何もしない()
    {
        using var session = SessionWithPatches(3, out _);
        var before = Names(session);
        var changed = 0;
        session.Changed += (_, _) => changed++;

        session.MovePatch(1, 1);
        session.MovePatch(-1, 0);
        session.MovePatch(0, 3);
        session.MovePatch(5, 0);

        Assert.Equal(before, Names(session));
        Assert.Equal(0, changed);
    }

    [Fact]
    public void 並べ替えても_グラフは作り直さない()
    {
        using var session = SessionWithPatches(3, out var ids);
        var node = session.GetNode(ids[0]);

        session.MovePatch(2, 0);

        Assert.Same(node, session.GetNode(ids[0]));
    }

    [Fact]
    public void 並べ替えたあとに切り替えると_動かしたあとの中身になる()
    {
        using var session = SessionWithPatches(3, out var ids);   // 曲 1 (0 dB)、曲 2 (−3 dB)、曲 3 (−6 dB)。今は曲 3
        session.MovePatch(0, 2);                                  // 曲 2, 曲 3, 曲 1。今 (曲 3) は番号 1

        Assert.Equal(1, session.CurrentPatch);
        session.SwitchPatch(2);                                   // 曲 1 へ
        Assert.Equal(0.0, NodeSettings.GetDouble(session.Graph.FindNode(ids[0])!.Settings, "gainDb", 99));
        session.SwitchPatch(0);                                   // 曲 2 へ
        Assert.Equal(-3.0, NodeSettings.GetDouble(session.Graph.FindNode(ids[0])!.Settings, "gainDb", 99));
    }

    // ---- メモと端の動き (保存) ----

    [Fact]
    public void メモと端の動きは_保存して読み戻せる_並べ替えも残る()
    {
        using var session = SessionWithPatches(3, out _);
        session.SetPatchNote(0, "テンポ 120。イントロはピアノだけ");
        session.SetPatchNote(2, "最後の曲");
        session.SetPatchWrap(true);
        session.MovePatch(2, 0);

        var json = session.Save().ToJson();
        using var loaded = new GraphSession();
        Assert.Empty(loaded.Load(ProjectDocument.FromJson(json)));

        Assert.Equal("曲 3,曲 1,曲 2", Names(loaded));
        Assert.Equal("最後の曲", loaded.Patches[0].Note);
        Assert.Equal("テンポ 120。イントロはピアノだけ", loaded.Patches[1].Note);
        Assert.Equal("", loaded.Patches[2].Note);
        Assert.True(loaded.PatchSwitch.WrapAround);
    }

    [Fact]
    public void 項目のない古いファイルは_メモが空で_端で止まる()
    {
        using var session = SessionWithPatches(2, out _);
        var node = JsonNode.Parse(session.Save().ToJson())!.AsObject();
        // メモ・端の動き・フェードの項目を消した、古い形のファイルにする
        foreach (var patch in node["patches"]!.AsArray()) patch!.AsObject().Remove("note");
        node["patchSwitch"]!.AsObject().Remove("wrapAround");

        using var loaded = new GraphSession();
        Assert.Empty(loaded.Load(ProjectDocument.FromJson(node.ToJsonString())));

        Assert.All(loaded.Patches, p => Assert.Equal("", p.Note));
        Assert.False(loaded.PatchSwitch.WrapAround);
        Assert.False(new PatchSwitchSettings().WrapAround);
    }

    [Fact]
    public void 端の動きを変えても_ほかの切り替えの設定は変わらず_デバイスも開き直さない()
    {
        using var session = SessionWithPatches(2, out _);
        var device = new Tumiki.Core.Devices.MidiDeviceRef(Tumiki.Core.Devices.MidiApi.WinMM, "dev", "テスト用");
        session.SetPatchSwitch(new PatchSwitchSettings { Enabled = false, Device = device, Channel = 5, FadeMs = 80 });
        var changed = 0;
        session.Changed += (_, _) => changed++;

        session.SetPatchWrap(true);

        Assert.True(session.PatchSwitch.WrapAround);
        Assert.Equal(device, session.PatchSwitch.Device);
        Assert.Equal(5, session.PatchSwitch.Channel);
        Assert.Equal(80, session.PatchSwitch.FadeMs);
        Assert.Equal(1, changed);
        session.SetPatchWrap(true);                  // 同じ値は、何もしない
        Assert.Equal(1, changed);
    }

    [Fact]
    public void メモは_パッチを切り替えても_保存しても消えない()
    {
        using var session = SessionWithPatches(3, out _);          // 今は曲 3
        session.SetPatchNote(2, "今のパッチのメモ");
        session.SetPatchNote(0, "別のパッチのメモ");

        session.SwitchPatch(0);                                    // 今のパッチを書き戻して切り替える
        session.SwitchPatch(2);
        _ = session.Save();                                        // 保存でも、今のパッチを書き戻す

        Assert.Equal("別のパッチのメモ", session.Patches[0].Note);
        Assert.Equal("今のパッチのメモ", session.Patches[2].Note);
    }

    // ---- 外部操作 (MIDI の割り当てと OSC) の「次へ / 前へ」----

    static ControlCommand? Osc(string address, params object?[] args) => OscMapping.Translate(new OscMessage(address, args));

    [Fact]
    public void OSCの次へと前へは_押したときだけ操作になる_番号の指定は今までどおり()
    {
        Assert.Equal(ControlKind.PatchNext, Osc("/patch/next")!.Kind);              // 引数なしも、押したとして扱う
        Assert.Equal(ControlKind.PatchNext, Osc("/patch/next", 1)!.Kind);
        Assert.Null(Osc("/patch/next", 0));                                          // 離したとき
        Assert.Equal(ControlKind.PatchPrevious, Osc("/patch/prev")!.Kind);
        Assert.Equal(ControlKind.PatchPrevious, Osc("/patch/previous", 1.0f)!.Kind);
        Assert.Null(Osc("/patch/prev", 0));

        var byNumber = Osc("/patch", 2)!;
        Assert.Equal(ControlKind.Patch, byNumber.Kind);
        Assert.Equal(2, byNumber.Value);
    }

    [Theory]
    [InlineData(ControlKind.PatchNext)]
    [InlineData(ControlKind.PatchPrevious)]
    public void MIDIの割り当ては_CCもノートも_押したときだけ操作になる(ControlKind kind)
    {
        var cc = new ControlBinding { Kind = kind, Number = 20, Source = ControlSource.Cc };
        Assert.Equal(kind, MidiControlMapper.Map(cc, 0xB0, 20, 127)!.Kind);
        Assert.Null(MidiControlMapper.Map(cc, 0xB0, 20, 10));

        var note = new ControlBinding { Kind = kind, Number = 60, Source = ControlSource.Note };
        Assert.Equal(kind, MidiControlMapper.Map(note, 0x90, 60, 100)!.Kind);
        Assert.Null(MidiControlMapper.Map(note, 0x90, 60, 0));   // ノートオフ (ベロシティ 0) は、離した
        Assert.Null(MidiControlMapper.Map(note, 0x80, 60, 64));
    }

    [Fact]
    public void 次へと前へは_画面スレッドが取り出すまで歩数として貯まり_取り出すと空になる()
    {
        using var session = new GraphSession();
        var control = session.ExternalControl;

        control.Enqueue(new ControlCommand(ControlKind.PatchNext));
        control.Enqueue(new ControlCommand(ControlKind.PatchNext));
        control.Enqueue(new ControlCommand(ControlKind.PatchNext));
        Assert.Equal(0, session.TakePatchSteps());        // まだ適用 (Pump) していない
        session.PumpControl();

        Assert.Equal(3, session.TakePatchSteps());
        Assert.Equal(0, session.TakePatchSteps());

        control.Enqueue(new ControlCommand(ControlKind.PatchNext));
        control.Enqueue(new ControlCommand(ControlKind.PatchPrevious));
        control.Enqueue(new ControlCommand(ControlKind.PatchPrevious));
        session.PumpControl();
        Assert.Equal(-1, session.TakePatchSteps());       // +1 と −1 −1 が打ち消し合って、−1
    }

    // ---- 切り替えの手順 (続けて頼んだときの移り先) ----

    [Fact]
    public async Task 切り替え中の移り先は_最後の頼みになり_終わると空になる()
    {
        var gate = new TaskCompletionSource();
        var log = new List<int>();
        var coordinator = new PatchSwitchCoordinator(() => true, () => 10, (_, _) => { }, i => log.Add(i), _ => gate.Task);
        Assert.Null(coordinator.TargetIndex);

        var first = coordinator.SwitchAsync(1);              // フェードの待ちで止まる
        Assert.Equal(1, coordinator.TargetIndex);
        await coordinator.SwitchAsync(2);
        Assert.Equal(2, coordinator.TargetIndex);
        await coordinator.SwitchAsync(3);
        Assert.Equal(3, coordinator.TargetIndex);

        gate.SetResult();
        await first;

        Assert.Equal([1, 3], log);
        Assert.Null(coordinator.TargetIndex);
    }

    [Fact]
    public async Task 次へを続けて踏んでも_移り先を基準にすれば_1つずつ進む()
    {
        var gate = new TaskCompletionSource();
        var log = new List<int>();
        var current = 0;
        var coordinator = new PatchSwitchCoordinator(() => true, () => 10, (_, _) => { }, i => { log.Add(i); current = i; }, _ => gate.Task);

        // 画面の StepPatch と同じ: 基準 = 切り替え中の移り先、なければ今の番号
        void Step(int steps)
        {
            var from = coordinator.TargetIndex ?? current;
            var target = PatchStepper.Resolve(from, steps, 5, wrap: false);
            if (target != from) _ = coordinator.SwitchAsync(target);
        }

        Step(1);      // 0 → 1
        Step(1);      // 切り替えの待ちの間: 1 → 2 (今の番号はまだ 0 のまま)
        Step(1);      // 2 → 3
        Assert.Equal(3, coordinator.TargetIndex);
        Assert.Equal(0, current);

        gate.SetResult();
        await Task.Yield();
        await Task.Delay(50, TestContext.Current.CancellationToken);

        Assert.Equal(3, current);                             // 最後の頼みに着く
        Assert.Equal([1, 3], log);                            // 間の頼み (2) は捨てられる
    }
}