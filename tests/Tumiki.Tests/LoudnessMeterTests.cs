// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Text.Json.Nodes;
using Tumiki.Audio.Engine;
using Tumiki.Audio.Nodes;

namespace Tumiki.Tests;

/// <summary>ラウドネスメーター (ITU-R BS.1770 / EBU R128)。規格のテスト信号 (サイン波) で確かめる。</summary>
public sealed class LoudnessMeterTests
{
    const int Block = 480;

    static float Db(double db) => (float)Math.Pow(10, db / 20);

    /// <summary>サイン波を seconds 秒分、meter に流す。phase は流した分だけ進む (続けて流せる)。</summary>
    static void Feed(LoudnessMeter meter, double seconds, double ampDb, double freq = 997, bool left = true, bool right = true, double phaseOffset = 0, long start = 0)
    {
        var rate = meter.SampleRate;
        var total = (long)(seconds * rate);
        var l = new float[Block];
        var r = new float[Block];
        for (long done = 0; done < total; done += Block)
        {
            var n = (int)Math.Min(Block, total - done);
            for (int i = 0; i < n; i++)
            {
                var s = (float)(Db(ampDb) * Math.Sin(2 * Math.PI * freq * (start + done + i) / rate + phaseOffset));
                l[i] = left ? s : 0;
                r[i] = right ? s : 0;
            }
            meter.Process(l.AsSpan(0, n), r.AsSpan(0, n));
        }
    }

    [Theory]
    [InlineData(44100)]
    [InlineData(48000)]
    [InlineData(96000)]
    public void 左右に997Hzの_マイナス20dBFSを流すと_どのレートでも約マイナス20LUFS(int rate)
    {
        var meter = new LoudnessMeter(rate);

        Feed(meter, 5, -20);

        Assert.InRange(meter.Momentary, -20.15, -19.85);
        Assert.InRange(meter.ShortTerm, -20.15, -19.85);
        Assert.InRange(meter.Integrated, -20.15, -19.85);
        Assert.InRange(meter.TruePeakDb, -20.3, -19.7);
    }

    [Fact]
    public void 片方のチャンネルだけなら_3dB下がる()
    {
        var meter = new LoudnessMeter(48000);

        Feed(meter, 5, -20, right: false);

        Assert.InRange(meter.Integrated, -23.15, -22.85);
    }

    [Fact]
    public void サンプルの間のピークも_True_Peakとして見つける()
    {
        // fs/4 のサイン波を 45 度ずらすと、どのサンプルも ±0.707 (サンプルのピークは −3 dBFS) だが、本当のピークは 0 dBFS
        var meter = new LoudnessMeter(48000);

        Feed(meter, 1, 0, freq: 12000, phaseOffset: Math.PI / 4);

        Assert.InRange(meter.TruePeakDb, -0.5, 0.3);
    }

    [Fact]
    public void 無音は_測れていない_ゲートで_Integratedは出ない()
    {
        var meter = new LoudnessMeter(48000);

        Feed(meter, 5, -200); // ほぼ無音

        Assert.True(double.IsNaN(meter.Integrated));
        Assert.False(meter.Momentary > -70);
    }

    [Fact]
    public void 測り始めの前は_値が出ない()
    {
        var meter = new LoudnessMeter(48000);

        Feed(meter, 0.2, -20); // 400 ms に足りない

        Assert.True(double.IsNaN(meter.Momentary));
        Assert.True(double.IsNaN(meter.Integrated));
        Assert.True(double.IsNaN(meter.ShortTerm));
    }

    [Fact]
    public void 小さい音は_相対ゲートで外れ_Integratedは大きい音で決まる()
    {
        var meter = new LoudnessMeter(48000);

        Feed(meter, 10, -20);
        Feed(meter, 10, -50, start: 480000);

        // 平均の −10 LU より下のブロックは捨てるので、−50 のほうは効かない (境目のブロックが少しだけ混じる)
        Assert.InRange(meter.Integrated, -20.3, -19.9);
    }

    [Fact]
    public void 一定の音は_LRAがほぼ0_大きさの違う2つの区間は_その差になる()
    {
        var steady = new LoudnessMeter(48000);
        Feed(steady, 12, -20);
        Assert.InRange(steady.LoudnessRange, 0, 0.3);

        var changing = new LoudnessMeter(48000);
        Feed(changing, 12, -20);
        Feed(changing, 12, -30, start: 12 * 48000);
        Assert.InRange(changing.LoudnessRange, 9.0, 10.5);
    }

    [Fact]
    public void リセットすると_すべての値が消える()
    {
        var meter = new LoudnessMeter(48000);
        Feed(meter, 5, -20);
        Assert.False(double.IsNaN(meter.Integrated));

        meter.Reset();

        Assert.True(double.IsNaN(meter.Momentary));
        Assert.True(double.IsNaN(meter.ShortTerm));
        Assert.True(double.IsNaN(meter.Integrated));
        Assert.True(double.IsNaN(meter.LoudnessRange));
        Assert.True(double.IsNaN(meter.TruePeakDb));
        // 測り直せる
        Feed(meter, 5, -30);
        Assert.InRange(meter.Integrated, -30.15, -29.85);
    }

    // ---- ノード ----

    static ProcessContext Context(bool playing) => new(2, 2, 0, 0, Block)
    {
        Frames = Block,
        SampleRate = 48000,
        Transport = TransportState.Default with { IsPlaying = playing },
    };

    [Fact]
    public void ノードは_入力をそのまま出力へ通し_測る()
    {
        using var node = new LoudnessMeterNode(new JsonObject());
        node.Prepare(new EngineFormat(48000, Block));
        var ctx = Context(playing: false);
        for (int block = 0; block < 500; block++)
        {
            for (int i = 0; i < Block; i++)
            {
                var s = (float)(Db(-20) * Math.Sin(2 * Math.PI * 997 * (block * Block + i) / 48000.0));
                ctx.AudioInputs[0][i] = s;
                ctx.AudioInputs[1][i] = s;
            }
            node.Process(ctx);
        }

        Assert.Equal(ctx.AudioInputs[0].Take(Block), ctx.AudioOutputs[0].Take(Block));
        Assert.Equal(ctx.AudioInputs[1].Take(Block), ctx.AudioOutputs[1].Take(Block));
        Assert.InRange(node.Integrated, -20.15, -19.85);
    }

    [Fact]
    public void 再生中だけ測る設定では_止まっているあいだは測らない()
    {
        using var node = new LoudnessMeterNode(new JsonObject { ["whilePlaying"] = true });
        node.Prepare(new EngineFormat(48000, Block));
        var ctx = Context(playing: false);
        Array.Fill(ctx.AudioInputs[0], 0.5f);
        Array.Fill(ctx.AudioInputs[1], 0.5f);
        for (int i = 0; i < 100; i++) node.Process(ctx);
        Assert.True(double.IsNaN(node.Momentary));

        ctx.Transport = TransportState.Default with { IsPlaying = true };
        for (int i = 0; i < 100; i++) node.Process(ctx);
        Assert.False(double.IsNaN(node.Momentary));
    }

    [Fact]
    public void ノードは_リセットの依頼で測り直し_エンジンを開始し直しても測り直す()
    {
        using var node = new LoudnessMeterNode(new JsonObject());
        node.Prepare(new EngineFormat(48000, Block));
        var ctx = Context(playing: true);
        Array.Fill(ctx.AudioInputs[0], 0.1f);
        Array.Fill(ctx.AudioInputs[1], 0.1f);
        for (int i = 0; i < 100; i++) node.Process(ctx);
        Assert.False(double.IsNaN(node.Momentary));

        node.RequestReset();
        node.Process(ctx); // 次のブロックの先頭で測り直す (このブロックの分から測り始める)
        Assert.True(double.IsNaN(node.Integrated)); // 400 ms に足りない

        for (int i = 0; i < 100; i++) node.Process(ctx);
        Assert.False(double.IsNaN(node.Integrated));

        node.Prepare(new EngineFormat(48000, Block)); // エンジンを開始し直す
        Assert.True(double.IsNaN(node.Integrated));
    }

    [Fact]
    public void ノードは_一覧に出て_ステレオの入出力を持つ()
    {
        var type = NodeRegistry.Find(LoudnessMeterNode.TypeId)!;
        Assert.True(type.InPalette);
        Assert.Equal(NodeRegistry.Categories.Analysis, type.Category);
        Assert.False(string.IsNullOrWhiteSpace(type.Aliases));
        using var node = type.Create(new JsonObject());
        Assert.Equal(["in1", "in2"], node.Ports.Where(p => p.Direction == Tumiki.Core.Graph.PortDirection.Input).Select(p => p.Id));
        Assert.Equal(["out1", "out2"], node.Ports.Where(p => p.Direction == Tumiki.Core.Graph.PortDirection.Output).Select(p => p.Id));
    }
}
