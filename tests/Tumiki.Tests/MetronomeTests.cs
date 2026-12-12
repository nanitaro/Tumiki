// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Text.Json.Nodes;
using Tumiki.Audio.Engine;
using Tumiki.Audio.Nodes;

namespace Tumiki.Tests;

public class MetronomeTests
{
    const int Rate = 48000;

    sealed record Run(List<float> Samples, List<(long Position, byte Status, byte Note, byte Velocity)> Midi);

    /// <summary>トランスポートを進めながら、メトロノームを total サンプル分動かす。beforeBlock でブロックごとに操作できる。</summary>
    static Run Play(JsonObject settings, int block, int total, bool playing = true, Action<Transport, long>? beforeBlock = null)
    {
        var node = new MetronomeNode(settings);
        node.Prepare(new EngineFormat(Rate, block));
        var transport = new Transport { Tempo = 120, IsPlaying = playing };
        var ctx = new ProcessContext(0, 2, 0, 1, block) { Frames = block, SampleRate = Rate };
        var run = new Run([], []);
        for (long position = 0; position < total; position += block)
        {
            beforeBlock?.Invoke(transport, position);
            ctx.Transport = transport.Begin();
            ctx.AudioOutputs[0].AsSpan().Clear();
            ctx.AudioOutputs[1].AsSpan().Clear();
            ctx.MidiOutputs[0].Clear();
            node.Process(ctx);
            run.Samples.AddRange(ctx.AudioOutputs[0]);
            foreach (var m in ctx.MidiOutputs[0].Messages) run.Midi.Add((position + m.Offset, m.Status, m.Data1, m.Data2));
            transport.Advance(block, Rate);
        }
        return run;
    }

    /// <summary>音の立ち上がり (無音のあとに音が出た位置) を返す。</summary>
    static List<int> Onsets(List<float> samples)
    {
        var onsets = new List<int>();
        var silent = int.MaxValue; // 始まる前は無音とみなす
        for (int i = 0; i < samples.Count; i++)
        {
            if (samples[i] == 0)
            {
                if (silent < int.MaxValue) silent++;
                continue;
            }
            if (silent > 100) onsets.Add(i);
            silent = 0;
        }
        return onsets;
    }

    /// <summary>クリックの立ち上がりは sin(0) = 0 から始まるので、最初の 0 でないサンプルは 1 つ後ろになる。</summary>
    static List<int> ClickStarts(List<float> samples) => [.. Onsets(samples).Select(o => o - 1)];

    [Theory]
    [InlineData(256)] // 拍がブロックの途中に来る
    [InlineData(480)] // 拍がブロックの境目ちょうどに来る (24000 = 480 × 50)
    public void 拍の頭ごとに_サンプル単位で鳴り_小節の頭を強調する(int block)
    {
        var run = Play(new JsonObject(), block, 5 * 24000 + 2000);

        Assert.Equal([0, 24000, 48000, 72000, 96000, 120000], ClickStarts(run.Samples).Select(o => Math.Max(o, 0)));
        float Peak(int start) => run.Samples.Skip(start).Take(1440).Max(Math.Abs);
        Assert.True(Peak(0) > Peak(24000) * 1.2f, "小節の頭が強調されていない");
        Assert.True(Peak(96000) > Peak(72000) * 1.2f, "5 拍目 (次の小節の頭) が強調されていない");

        var notes = run.Midi.Where(m => m.Status == 0x99).ToList();
        Assert.Equal([0L, 24000, 48000, 72000, 96000, 120000], notes.Select(n => n.Position));
        Assert.Equal([MetronomeNode.AccentNote, MetronomeNode.BeatNote, MetronomeNode.BeatNote, MetronomeNode.BeatNote, MetronomeNode.AccentNote, MetronomeNode.BeatNote],
            notes.Select(n => n.Note));
        // ノートオフは 30 ms (1440 サンプル) 後
        var offs = run.Midi.Where(m => m.Status == 0x89).Select(m => m.Position).ToList();
        Assert.Equal(notes.Select(n => n.Position + 1440), offs);
    }

    [Fact]
    public void 強調しない設定では_すべて同じ音になる()
    {
        var run = Play(new JsonObject { ["accent"] = false }, 256, 3 * 24000);
        Assert.All(run.Midi.Where(m => m.Status == 0x99), n => Assert.Equal(MetronomeNode.BeatNote, n.Note));
    }

    [Fact]
    public void 停止中は鳴らず_停止中も鳴らす設定なら鳴る()
    {
        var stopped = Play(new JsonObject(), 256, 3 * 24000, playing: false);
        Assert.All(stopped.Samples, s => Assert.Equal(0f, s));
        Assert.Empty(stopped.Midi);

        var free = Play(new JsonObject { ["whenStopped"] = true }, 256, 2 * 24000 + 1000, playing: false);
        Assert.Equal([0, 24000, 48000], ClickStarts(free.Samples).Select(o => Math.Max(o, 0)));
    }

    [Fact]
    public void 巻き戻すと_また頭から鳴る()
    {
        // 1.5 拍 (36000 サンプル) のところで巻き戻す。次のブロックの先頭で位置が 0 に戻る
        var run = Play(new JsonObject(), 480, 36000 + 24000 + 1000, beforeBlock: (t, position) =>
        {
            if (position == 36000) t.Rewind();
        });
        Assert.Equal([0L, 24000, 36000, 60000], run.Midi.Where(m => m.Status == 0x99).Select(m => m.Position));
        Assert.Equal(MetronomeNode.AccentNote, run.Midi.Where(m => m.Status == 0x99).ElementAt(2).Note);
    }

    [Fact]
    public void 拍子の分母に合わせて拍の長さが変わる()
    {
        // 6/8 拍子: 1 拍は 8 分音符 (120 BPM で 12000 サンプル)、6 拍ごとに強調
        var run = Play(new JsonObject(), 256, 6 * 12000 + 1000, beforeBlock: (t, position) =>
        {
            if (position == 0) { t.TimeSigNumerator = 6; t.TimeSigDenominator = 8; }
        });
        var notes = run.Midi.Where(m => m.Status == 0x99).ToList();
        Assert.Equal(Enumerable.Range(0, 7).Select(i => (long)i * 12000), notes.Select(n => n.Position));
        Assert.Equal(MetronomeNode.AccentNote, notes[6].Note);
    }
}
