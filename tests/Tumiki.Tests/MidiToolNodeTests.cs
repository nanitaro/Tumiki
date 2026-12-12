// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Text.Json.Nodes;
using Tumiki.Audio.Engine;
using Tumiki.Audio.Nodes;

namespace Tumiki.Tests;

public class MidiToolNodeTests
{
    const int Rate = 48000;

    static ProcessContext Context(int outputs = 1, int frames = 256) =>
        new(0, 0, 1, outputs, frames) { Frames = frames, SampleRate = Rate };

    /// <summary>入力を入れて 1 ブロック処理し、出力 index のメッセージを返す。</summary>
    static List<MidiMessage> Run(IAudioNode node, ProcessContext ctx, IEnumerable<MidiMessage> input, int output = 0)
    {
        ctx.MidiInputs[0].Clear();
        foreach (var m in input) ctx.MidiInputs[0].Add(m);
        foreach (var o in ctx.MidiOutputs) o.Clear();
        node.Process(ctx);
        return [.. ctx.MidiOutputs[output].Messages.ToArray()];
    }

    static MidiMessage On(int ch, int note, int vel = 100, int offset = 0) => new(offset, (byte)(0x90 | ch), (byte)note, (byte)vel);

    static MidiMessage Off(int ch, int note, int offset = 0) => new(offset, (byte)(0x80 | ch), (byte)note, 0);

    // ---- トランスポーズ ----

    [Fact]
    public void トランスポーズは_ノートを半音単位でずらし_ノートオフも同じ音へ送る()
    {
        var node = new MidiTransposeNode(new JsonObject { ["semitones"] = 5 });
        var ctx = Context();

        var on = Run(node, ctx, [On(0, 60)]);
        var off = Run(node, ctx, [Off(0, 60)]);

        Assert.Equal([On(0, 65)], on);
        Assert.Equal([Off(0, 65)], off);
    }

    [Fact]
    public void 鳴らしている間に設定を変えても_ノートオフはノートオンの音へ届く()
    {
        var node = new MidiTransposeNode(new JsonObject { ["semitones"] = 5 });
        var ctx = Context();
        Run(node, ctx, [On(0, 60)]);

        node.TryApplySettings(new JsonObject { ["semitones"] = -12 });
        var off = Run(node, ctx, [Off(0, 60)]);

        Assert.Equal([Off(0, 65)], off); // 音が鳴りっぱなしにならない
    }

    [Fact]
    public void 範囲の外へ出る音は捨て_そのノートオフも捨てる()
    {
        var node = new MidiTransposeNode(new JsonObject { ["semitones"] = 20 });
        var ctx = Context();

        Assert.Empty(Run(node, ctx, [On(0, 120)]));
        Assert.Empty(Run(node, ctx, [Off(0, 120)]));
    }

    [Fact]
    public void ドラムのチャンネルは既定でずらさず_チャンネルの指定に合うものだけずらす()
    {
        var node = new MidiTransposeNode(new JsonObject { ["semitones"] = 2, ["channel"] = 1 });
        var ctx = Context();

        var result = Run(node, ctx, [On(9, 36), On(1, 60), On(0, 60)]);

        Assert.Equal([On(9, 36), On(1, 60), On(0, 62)], result);

        var all = new MidiTransposeNode(new JsonObject { ["semitones"] = 2, ["skipDrums"] = false });
        Assert.Equal([On(9, 38)], Run(all, Context(), [On(9, 36)]));
    }

    [Fact]
    public void トランスポーズは_ノート以外を通し_ベロシティ0のノートオンはノートオフとして扱う()
    {
        var node = new MidiTransposeNode(new JsonObject { ["semitones"] = 1 });
        var ctx = Context();
        var cc = new MidiMessage(0, 0xB0, 7, 100);
        Run(node, ctx, [On(0, 60)]);

        var result = Run(node, ctx, [cc, On(0, 60, vel: 0)]);

        Assert.Equal([cc, On(0, 61, vel: 0)], result);
    }

    [Fact]
    public void トランスポーズは_SysExを本体ごと通す()
    {
        var node = new MidiTransposeNode(new JsonObject());
        var ctx = Context();
        ctx.MidiInputs[0].Clear();
        ctx.MidiInputs[0].AddSysEx(0, [0xF0, 0x7E, 0xF7]);
        ctx.MidiOutputs[0].Clear();

        node.Process(ctx);

        var m = Assert.Single(ctx.MidiOutputs[0].Messages.ToArray());
        Assert.Equal([0xF0, 0x7E, 0xF7], ctx.MidiOutputs[0].GetSysEx(m).ToArray());
    }

    // ---- ベロシティ ----

    [Fact]
    public void ベロシティの曲線は_既定では変えず_ソフトで弱く_ハードで強くする()
    {
        var linear = new MidiVelocityNode(new JsonObject());
        Assert.Equal([On(0, 60, 64)], Run(linear, Context(), [On(0, 60, 64)]));

        var soft = new MidiVelocityNode(new JsonObject { ["curve"] = 2.0 });
        var hard = new MidiVelocityNode(new JsonObject { ["curve"] = 0.5 });
        var softVelocity = Run(soft, Context(), [On(0, 60, 64)])[0].Data2;
        var hardVelocity = Run(hard, Context(), [On(0, 60, 64)])[0].Data2;
        Assert.InRange(softVelocity, 1, 40);
        Assert.InRange(hardVelocity, 80, 127);
        // 最大は、どの曲線でも最大のまま
        Assert.Equal(127, Run(soft, Context(), [On(0, 60, 127)])[0].Data2);
    }

    [Fact]
    public void ベロシティの固定と範囲_ノートオフとベロシティ0のノートオンは変えない()
    {
        var fixedNode = new MidiVelocityNode(new JsonObject { ["fixedVelocity"] = 90 });
        Assert.Equal(90, Run(fixedNode, Context(), [On(0, 60, 10)])[0].Data2);

        var range = new MidiVelocityNode(new JsonObject { ["min"] = 40, ["max"] = 100 });
        var result = Run(range, Context(), [On(0, 60, 5), On(0, 61, 120), On(0, 62, 0), Off(0, 60)]);
        Assert.Equal([On(0, 60, 40), On(0, 61, 100), On(0, 62, 0), Off(0, 60)], result);
    }

    [Fact]
    public void ベロシティは_チャンネルの指定に合うものだけ変える()
    {
        var node = new MidiVelocityNode(new JsonObject { ["fixedVelocity"] = 50, ["channel"] = 2 });
        var result = Run(node, Context(), [On(0, 60, 100), On(1, 60, 100)]);
        Assert.Equal([On(0, 60, 100), On(1, 60, 50)], result);
    }

    // ---- 鍵盤の振り分け ----

    [Fact]
    public void 振り分けは_分かれ目より低い音を低へ_以上を高へ送る()
    {
        var node = new MidiSplitNode(new JsonObject { ["splitNote"] = 60 });
        var ctx = Context(outputs: 2);

        Run(node, ctx, [On(0, 59), On(0, 60), On(0, 72)]);

        Assert.Equal([On(0, 59)], ctx.MidiOutputs[0].Messages.ToArray());
        Assert.Equal([On(0, 60), On(0, 72)], ctx.MidiOutputs[1].Messages.ToArray());
    }

    [Fact]
    public void 振り分けは_鳴らしている間に分かれ目を変えても_ノートオフを同じ出力へ送る()
    {
        var node = new MidiSplitNode(new JsonObject { ["splitNote"] = 60 });
        var ctx = Context(outputs: 2);
        Run(node, ctx, [On(0, 65)]); // 高へ

        node.TryApplySettings(new JsonObject { ["splitNote"] = 70 }); // 65 は低になる
        Run(node, ctx, [Off(0, 65)]);

        Assert.Empty(ctx.MidiOutputs[0].Messages.ToArray());
        Assert.Equal([Off(0, 65)], ctx.MidiOutputs[1].Messages.ToArray());
    }

    [Fact]
    public void 振り分けは_ノート以外を両方へ送る()
    {
        var node = new MidiSplitNode(new JsonObject());
        var ctx = Context(outputs: 2);
        var pitchBend = new MidiMessage(0, 0xE0, 0, 64);

        Run(node, ctx, [pitchBend, new MidiMessage(0, 0xC0, 5, 0)]);

        Assert.Equal(2, ctx.MidiOutputs[0].Count);
        Assert.Equal(2, ctx.MidiOutputs[1].Count);
    }

    // ---- CC 変換 ----

    [Fact]
    public void CCは_別の番号へ変え_値の範囲も変えられる()
    {
        var node = new MidiCcNode(new JsonObject { ["source"] = 1, ["target"] = 74, ["outMin"] = 0, ["outMax"] = 64 });
        var result = Run(node, Context(), [new MidiMessage(0, 0xB0, 1, 127), new MidiMessage(0, 0xB0, 1, 0)]);
        Assert.Equal([new MidiMessage(0, 0xB0, 74, 64), new MidiMessage(0, 0xB0, 74, 0)], result);
    }

    [Fact]
    public void CCは_最小が最大より大きければ反転する()
    {
        var node = new MidiCcNode(new JsonObject { ["source"] = 11, ["target"] = 11, ["outMin"] = 127, ["outMax"] = 0 });
        var result = Run(node, Context(), [new MidiMessage(0, 0xB0, 11, 0), new MidiMessage(0, 0xB0, 11, 127)]);
        Assert.Equal([127, 0], result.Select(m => (int)m.Data2));
    }

    [Fact]
    public void CCを捨てる設定_ほかのCCを通さない設定_ノートはいつも通す()
    {
        var drop = new MidiCcNode(new JsonObject { ["source"] = 64, ["drop"] = true });
        var cc64 = new MidiMessage(0, 0xB0, 64, 127);
        var cc7 = new MidiMessage(0, 0xB0, 7, 100);
        Assert.Equal([cc7], Run(drop, Context(), [cc64, cc7]));

        var only = new MidiCcNode(new JsonObject { ["source"] = 1, ["target"] = 1, ["passOthers"] = false });
        var result = Run(only, Context(), [new MidiMessage(0, 0xB0, 1, 10), cc7, On(0, 60)]);
        Assert.Equal([new MidiMessage(0, 0xB0, 1, 10), On(0, 60)], result);
    }

    [Fact]
    public void CCは_チャンネルの指定に合わないものを変えない()
    {
        var node = new MidiCcNode(new JsonObject { ["source"] = 1, ["target"] = 2, ["channel"] = 2 });
        var onOtherChannel = new MidiMessage(0, 0xB0, 1, 50);
        var result = Run(node, Context(), [onOtherChannel, new MidiMessage(0, 0xB1, 1, 50)]);
        Assert.Equal([onOtherChannel, new MidiMessage(0, 0xB1, 2, 50)], result);
    }

    // ---- アルペジエーター ----

    sealed record Played(long Position, bool On, int Note);

    /// <summary>テンポ 120・48 kHz のトランスポートを進めながら、アルペジエーターに blocks ブロック流す。before でブロックごとに入力を作る。</summary>
    static List<Played> Arp(JsonObject settings, int blocks, Func<int, IEnumerable<MidiMessage>> input, bool playing = true, int block = 256,
        Action<MidiArpeggiatorNode>? after = null)
    {
        var node = new MidiArpeggiatorNode(settings);
        node.Prepare(new EngineFormat(Rate, block));
        var transport = new Transport { Tempo = 120, IsPlaying = playing };
        var ctx = Context(frames: block);
        var played = new List<Played>();
        for (int b = 0; b < blocks; b++)
        {
            ctx.Transport = transport.Begin();
            foreach (var m in Run(node, ctx, input(b)))
                if (m.Command is 0x90 or 0x80) played.Add(new Played((long)b * block + m.Offset, m.Command == 0x90 && m.Data2 > 0, m.Data1));
            transport.Advance(block, Rate);
            if (b == 0) after?.Invoke(node);
        }
        return played;
    }

    static JsonObject ArpSettings(int pattern = 0, int rate = 3, int octaves = 1, int gate = 50, bool latch = false) =>
        new() { ["pattern"] = pattern, ["rate"] = rate, ["octaves"] = octaves, ["gate"] = (double)gate, ["latch"] = latch };

    /// <summary>120 BPM で 1/16 = 0.25 拍 = 6000 サンプル。</summary>
    const int Sixteenth = 6000;

    static IEnumerable<MidiMessage> Chord(int block) => block == 0 ? [On(0, 64), On(0, 60), On(0, 67)] : [];

    [Fact]
    public void アルペジエーターは_上へ_音の高さの順に_ステップごとに1音ずつ鳴らす()
    {
        var played = Arp(ArpSettings(pattern: 0), blocks: 100, Chord); // 25600 サンプル

        var ons = played.Where(p => p.On).ToList();
        Assert.Equal([60, 64, 67, 60, 64], ons.Select(p => p.Note));
        Assert.Equal([0L, Sixteenth, 2 * Sixteenth, 3 * Sixteenth, 4 * Sixteenth], ons.Select(p => p.Position));
        // ゲート 50%: ステップの半分でノートオフ
        Assert.Equal(Sixteenth / 2, played.First(p => !p.On).Position);
    }

    [Fact]
    public void アルペジエーターの_下へ_上下_押した順()
    {
        Assert.Equal([67, 64, 60, 67, 64], Arp(ArpSettings(pattern: 1), 100, Chord).Where(p => p.On).Select(p => p.Note));
        // 上下は、端の音を 2 回鳴らさない
        Assert.Equal([60, 64, 67, 64, 60, 64], Arp(ArpSettings(pattern: 2), 120, Chord).Where(p => p.On).Select(p => p.Note));
        Assert.Equal([64, 60, 67, 64, 60], Arp(ArpSettings(pattern: 4), 100, Chord).Where(p => p.On).Select(p => p.Note));
    }

    [Fact]
    public void アルペジエーターは_音域を上のオクターブへ広げる()
    {
        var notes = Arp(ArpSettings(pattern: 0, octaves: 2), 150, b => b == 0 ? [On(0, 60), On(0, 64)] : [])
            .Where(p => p.On).Select(p => p.Note).Take(5).ToList();
        Assert.Equal([60, 64, 72, 76, 60], notes);
    }

    [Fact]
    public void アルペジエーターは_ランダムでも_押している音のどれかを鳴らす()
    {
        var notes = Arp(ArpSettings(pattern: 3, rate: 5), 200, Chord).Where(p => p.On).Select(p => p.Note).ToList();
        Assert.True(notes.Count > 10);
        Assert.All(notes, n => Assert.Contains(n, new[] { 60, 64, 67 }));
        Assert.True(notes.Distinct().Count() > 1, "同じ音ばかりで、ランダムになっていない");
    }

    [Fact]
    public void アルペジエーターは_鍵盤を離すと_鳴らしている音をすぐ止め_ノートは通さない()
    {
        var played = Arp(ArpSettings(gate: 100), 40, b => b switch
        {
            0 => [On(0, 60)],
            5 => [Off(0, 60, offset: 10)],
            _ => [],
        });

        // 離した位置 (5 ブロック目の 10 サンプル目) で、ノートオフ。そのあとは鳴らさない
        var last = played[^1];
        Assert.False(last.On);
        Assert.Equal(5 * 256 + 10, last.Position);
        Assert.Equal(1, played.Count(p => p.On));
        // 入力のノートがそのまま出力へ出ていない (60 のノートオンは、アルペジオの 1 回だけ)
    }

    [Fact]
    public void アルペジエーターのラッチは_離しても続け_新しく弾き始めると入れ替わる()
    {
        var played = Arp(ArpSettings(latch: true), 200, b => b switch
        {
            0 => [On(0, 60)],
            1 => [Off(0, 60)],
            120 => [On(0, 72)],
            _ => [],
        });

        // 離したあとも 60 が続き、120 ブロック目 (30720 サンプル) からは 72 だけになる
        Assert.Contains(played, p => p.On && p.Note == 60 && p.Position > 2 * 256);
        Assert.DoesNotContain(played, p => p.On && p.Note == 60 && p.Position > 120 * 256 + Sixteenth);
        Assert.Contains(played, p => p.On && p.Note == 72);
    }

    [Fact]
    public void アルペジエーターは_ノート以外を通し_パニックで止まる()
    {
        var node = new MidiArpeggiatorNode(ArpSettings(gate: 100));
        node.Prepare(new EngineFormat(Rate, 256));
        var transport = new Transport { Tempo = 120, IsPlaying = true };
        var ctx = Context();
        ctx.Transport = transport.Begin();
        var cc = new MidiMessage(0, 0xB0, 7, 100);

        var first = Run(node, ctx, [On(0, 60), cc]);
        Assert.Contains(cc, first);
        Assert.Contains(first, m => m.Command == 0x90);

        node.Panic();
        var after = Run(node, ctx, []);

        Assert.Equal([Off(0, 60)], after);
        Assert.Empty(Run(node, ctx, [])); // 押している音も捨てたので、そのあとは鳴らさない
    }

    [Fact]
    public void アルペジエーターは_止まっているときも_自分の位置で鳴らし続ける()
    {
        var played = Arp(ArpSettings(), 100, Chord, playing: false);
        Assert.Equal([0L, Sixteenth, 2 * Sixteenth], played.Where(p => p.On).Take(3).Select(p => p.Position));
    }

    [Fact]
    public void アルペジエーターの出力は_時刻の順に並ぶ()
    {
        var node = new MidiArpeggiatorNode(ArpSettings(gate: 100, rate: 5));
        node.Prepare(new EngineFormat(Rate, 256));
        var transport = new Transport { Tempo = 400, IsPlaying = true };
        var ctx = Context();
        for (int b = 0; b < 60; b++)
        {
            ctx.Transport = transport.Begin();
            var result = Run(node, ctx, b == 0 ? [On(0, 60), On(0, 64), On(0, 67)] : b == 30 ? [Off(0, 64, offset: 3), cc()] : []);
            Assert.Equal(result.OrderBy(m => m.Offset).Select(m => m.Offset), result.Select(m => m.Offset));
            transport.Advance(256, Rate);
        }

        static MidiMessage cc() => new(100, 0xB0, 1, 1);
    }
}
