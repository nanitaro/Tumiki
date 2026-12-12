// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Text.Json.Nodes;
using NAudio.Effects;
using NAudio.Wave;
using Tumiki.Audio.Engine;
using Tumiki.Audio.Nodes;
using Tumiki.Audio.Session;

namespace Tumiki.Tests;

/// <summary>NAudio のエフェクトを包んだノード。</summary>
public sealed class EffectNodeTests
{
    const int Rate = 48000;
    const int Block = 480;

    static EffectNode Create(string key, JsonObject? settings = null)
    {
        var info = EffectCatalog.All.Single(e => e.Key == key);
        var node = new EffectNode(settings ?? [], info.Create);
        node.Prepare(new EngineFormat(Rate, Block));
        return node;
    }

    static ProcessContext Context() => new(2, 2, 0, 0, Block) { Frames = Block, SampleRate = Rate };

    /// <summary>サイン波 (振幅 amp) を、次のブロックの分だけ入力へ書く。block は何ブロック目か (位相をつなげるため)。</summary>
    static void Sine(ProcessContext ctx, int block, double amp, double freq = 1000)
    {
        for (int i = 0; i < Block; i++)
        {
            var s = (float)(amp * Math.Sin(2 * Math.PI * freq * (block * Block + i) / Rate));
            ctx.AudioInputs[0][i] = s;
            ctx.AudioInputs[1][i] = s;
        }
    }

    static double Peak(ProcessContext ctx) =>
        Math.Max(ctx.AudioOutputs[0].Take(Block).Max(Math.Abs), ctx.AudioOutputs[1].Take(Block).Max(Math.Abs));

    static double Rms(float[] buffer) => Math.Sqrt(buffer.Take(Block).Sum(s => (double)s * s) / Block);

    // ---- 一覧 ----

    [Fact]
    public void 全エフェクトが_分類エフェクトで_別名と日本語名を持ち_一覧に並ぶ()
    {
        Assert.Equal(24, EffectCatalog.All.Count);
        Assert.Equal(EffectCatalog.All.Count, EffectCatalog.All.Select(e => e.TypeId).Distinct().Count());
        foreach (var info in EffectCatalog.All)
        {
            var type = NodeRegistry.Find(info.TypeId);
            Assert.NotNull(type);
            Assert.Equal(NodeRegistry.Categories.Effects, type!.Category);
            Assert.True(type.InPalette);
            Assert.False(string.IsNullOrWhiteSpace(info.Aliases), info.Key);
            Assert.False(string.IsNullOrWhiteSpace(info.DisplayName), info.Key);
        }
    }

    [Fact]
    public void つまみの名前は_日本語の表にあり_抜けがあれば一覧になる()
    {
        // 表に抜けがあっても、英語のまま出るだけで、動く。ただし、抜けは、気づけるようにしておく
        var missing = new List<string>();
        foreach (var info in EffectCatalog.All)
        {
            var effect = info.Create();
            effect.Configure(WaveFormat.CreateIeeeFloatWaveFormat(Rate, 2));
            foreach (var p in ((IParameterized)effect).Parameters)
                if (!EffectLabels.Has(p.Name)) missing.Add($"{info.Key}: {p.Name}");
        }
        Assert.True(missing.Count == 0, "日本語の名前がないつまみ: " + string.Join(", ", missing));
        Assert.Equal("しらないつまみ", EffectLabels.Of("しらないつまみ")); // 表にない名前は、そのまま
        Assert.Equal("スレッショルド", EffectLabels.Of("Threshold"));
    }

    // ---- 動作 ----

    [Fact]
    public void 全エフェクトが_無音と大小のサイン波で_有限の値を出し_落ちない()
    {
        foreach (var info in EffectCatalog.All)
        {
            using var node = Create(info.Key);
            var ctx = Context();
            for (int block = 0; block < 60; block++)
            {
                if (block < 20) Array.Clear(ctx.AudioInputs[0]); // 無音
                else Sine(ctx, block, block < 40 ? 0.5 : 1.0, 440 + block * 10);
                if (block >= 20) Array.Copy(ctx.AudioInputs[0], ctx.AudioInputs[1], Block);
                node.Process(ctx);
                foreach (var channel in ctx.AudioOutputs.Take(2))
                    foreach (var s in channel.Take(Block))
                        Assert.True(float.IsFinite(s), $"{info.Key}: ブロック {block} に有限でない値");
            }
        }
    }

    [Fact]
    public void ミックス0なら元の音と同じ_1なら処理後の音()
    {
        using var dry = Create("saturation", new JsonObject { ["mix"] = 0.0, ["params"] = new JsonObject { ["Drive"] = 30.0 } });
        using var wet = Create("saturation", new JsonObject { ["mix"] = 1.0, ["params"] = new JsonObject { ["Drive"] = 30.0 } });
        var a = Context();
        var b = Context();
        double dryDiff = 0, wetDiff = 0;
        for (int block = 0; block < 40; block++)
        {
            Sine(a, block, 0.1);
            Sine(b, block, 0.1);
            dry.Process(a);
            wet.Process(b);
            if (block < 20) continue; // ミックスの切り替わり (なめらかに変わる) が落ち着いてから比べる
            for (int i = 0; i < Block; i++)
            {
                dryDiff = Math.Max(dryDiff, Math.Abs(a.AudioOutputs[0][i] - a.AudioInputs[0][i]));
                wetDiff = Math.Max(wetDiff, Math.Abs(b.AudioOutputs[0][i] - b.AudioInputs[0][i]));
            }
        }
        Assert.True(dryDiff < 1e-4, $"ミックス 0 で、元の音と違う: {dryDiff}");
        Assert.True(wetDiff > 0.05, $"ミックス 1 で、処理されていない: {wetDiff}");
    }

    [Fact]
    public void コンプレッサーは_スレッショルドを超える音を小さくし_ゲインリダクションを出す()
    {
        using var node = Create("compressor", new JsonObject { ["params"] = new JsonObject { ["Threshold"] = -30.0, ["Ratio"] = 8.0, ["Attack"] = 1.0 } });
        var ctx = Context();
        for (int block = 0; block < 100; block++)
        {
            Sine(ctx, block, 0.5);
            node.Process(ctx);
        }

        Assert.True(Rms(ctx.AudioOutputs[0]) < Rms(ctx.AudioInputs[0]) * 0.6, "圧縮されていない");
        var reduction = node.Parameters.Single(p => p.Name == "Gain Reduction").Value;
        Assert.True(reduction > 3, $"ゲインリダクションが出ない: {reduction}");
    }

    [Fact]
    public void リミッターは_シーリングを超えない()
    {
        using var node = Create("limiter", new JsonObject { ["params"] = new JsonObject { ["Ceiling"] = -6.0 } });
        var ctx = Context();
        var limit = Math.Pow(10, -6.0 / 20) * 1.05; // 少しの余裕
        for (int block = 0; block < 100; block++)
        {
            Sine(ctx, block, 1.0);
            node.Process(ctx);
            if (block > 20) Assert.True(Peak(ctx) <= limit, $"ブロック {block}: {Peak(ctx)} > {limit}");
        }
    }

    [Fact]
    public void ゲートは_小さい音を消し_大きい音を通す()
    {
        using var node = Create("gate", new JsonObject { ["params"] = new JsonObject { ["Threshold"] = -30.0, ["Range"] = -80.0 } });
        var ctx = Context();
        for (int block = 0; block < 60; block++)
        {
            Sine(ctx, block, 0.005); // −46 dBFS
            node.Process(ctx);
        }
        Assert.True(Rms(ctx.AudioOutputs[0]) < Rms(ctx.AudioInputs[0]) * 0.1, "小さい音が消えていない");

        for (int block = 60; block < 120; block++)
        {
            Sine(ctx, block, 0.5);
            node.Process(ctx);
        }
        Assert.True(Rms(ctx.AudioOutputs[0]) > Rms(ctx.AudioInputs[0]) * 0.8, "大きい音が通っていない");
    }

    [Fact]
    public void ディレイは_指定した時間のあとに音を出す()
    {
        using var node = Create("delay", new JsonObject { ["mix"] = 1.0, ["params"] = new JsonObject { ["Delay"] = 100.0, ["Feedback"] = 0.0 } });
        var ctx = Context();
        var outputs = new List<float>();
        for (int block = 0; block < 40; block++)
        {
            Array.Clear(ctx.AudioInputs[0]);
            Array.Clear(ctx.AudioInputs[1]);
            if (block == 0) ctx.AudioInputs[0][0] = ctx.AudioInputs[1][0] = 1f; // 最初に、1 サンプルのインパルス
            node.Process(ctx);
            outputs.AddRange(ctx.AudioOutputs[0].Take(Block));
        }

        var first = outputs.FindIndex(s => Math.Abs(s) > 0.3f);
        Assert.InRange(first, (int)(0.095 * Rate), (int)(0.105 * Rate)); // 100 ms ± 5 ms
    }

    [Fact]
    public void ステレオツールは_左右を入れ替え_位相を反転する()
    {
        using var node = Create("stereotool", new JsonObject { ["params"] = new JsonObject { ["Swap L/R"] = 1.0, ["Invert L"] = 1.0 } });
        var ctx = Context();
        Array.Fill(ctx.AudioInputs[0], 0.25f); // 左
        Array.Fill(ctx.AudioInputs[1], 0.75f); // 右
        for (int i = 0; i < 40; i++) node.Process(ctx); // ミックスの切り替わりを待つ

        Assert.Equal(-0.75f, ctx.AudioOutputs[0][Block - 1], 3); // 入れ替えて (左 = 元の右)、左を反転
        Assert.Equal(0.25f, ctx.AudioOutputs[1][Block - 1], 3);
    }

    [Fact]
    public void イコライザーは_ゲインを上げた帯域だけ持ち上げる()
    {
        using var node = Create("eq4", new JsonObject { ["params"] = new JsonObject { ["Mid 2 Freq"] = 2000.0, ["Mid 2 Gain"] = 12.0, ["Mid 2 Q"] = 2.0 } });
        var ctx = Context();
        double atBoost = 0, farAway = 0;
        foreach (var (freq, isBoost) in new[] { (2000.0, true), (100.0, false) })
        {
            for (int block = 0; block < 80; block++)
            {
                Sine(ctx, block, 0.1, freq);
                node.Process(ctx);
            }
            var gain = Rms(ctx.AudioOutputs[0]) / Rms(ctx.AudioInputs[0]);
            if (isBoost) atBoost = gain; else farAway = gain;
        }
        Assert.InRange(atBoost, 3.0, 4.5); // +12 dB は約 4 倍
        Assert.InRange(farAway, 0.85, 1.15);
    }

    // ---- つまみの反映 ----

    [Fact]
    public void つまみの変更は_エンジンが動いているあいだは_次のブロックの先頭で効く()
    {
        using var node = Create("saturation", new JsonObject { ["mix"] = 1.0, ["params"] = new JsonObject { ["Drive"] = 0.0, ["Output"] = 0.0 } });
        var ctx = Context();
        for (int block = 0; block < 10; block++)
        {
            Sine(ctx, block, 0.1);
            node.Process(ctx);
        }
        var before = Rms(ctx.AudioOutputs[0]);

        node.TryApplySettings(new JsonObject { ["mix"] = 1.0, ["params"] = new JsonObject { ["Drive"] = 0.0, ["Output"] = -12.0 } });
        // 適用は、次のブロックの先頭 (Drain)。続けて処理して、-12 dB のあとの音になる
        for (int block = 10; block < 20; block++)
        {
            Sine(ctx, block, 0.1);
            node.Process(ctx);
        }

        Assert.True(Rms(ctx.AudioOutputs[0]) < before * 0.4, $"出力が下がっていない: {before} → {Rms(ctx.AudioOutputs[0])}");
    }

    [Fact]
    public void エンジンが止まっているあいだの変更は_その場で効き_貯めすぎても最後の値が残る()
    {
        using var node = Create("saturation");
        node.OnEngineStopped();

        // キュー (256 件) より多く、続けて書く。最後の値が残ること
        for (int i = 0; i < 1000; i++)
            node.TryApplySettings(new JsonObject { ["params"] = new JsonObject { ["Drive"] = (double)(i % 36) } });
        node.TryApplySettings(new JsonObject { ["params"] = new JsonObject { ["Drive"] = 17.0 } });

        Assert.Equal(17f, node.Parameters.Single(p => p.Name == "Drive").Value);
    }

    [Fact]
    public void 保存された設定は_作り直しても_準備し直しても残る()
    {
        var settings = new JsonObject { ["mix"] = 0.4, ["params"] = new JsonObject { ["Threshold"] = -42.0, ["Detector"] = 1.0 } };
        using var node = Create("compressor", settings);

        node.Prepare(new EngineFormat(44100, 256)); // エンジンの形式が変わっても

        Assert.Equal(-42f, node.Parameters.Single(p => p.Name == "Threshold").Value);
        Assert.Equal(1f, node.Parameters.Single(p => p.Name == "Detector").Value);
        Assert.Equal(0.4f, node.Mix, 3);
    }

    [Fact]
    public void つまみの範囲の外の値は_丸められる_おかしい設定でも落ちない()
    {
        var settings = new JsonObject
        {
            ["mix"] = 9.0,
            ["params"] = new JsonObject { ["Ratio"] = 9999.0, ["Threshold"] = "ひくい", ["ない"] = 1.0 },
        };

        using var node = Create("compressor", settings);

        Assert.Equal(20f, node.Parameters.Single(p => p.Name == "Ratio").Value); // 最大 20 に丸める
        Assert.Equal(-18f, node.Parameters.Single(p => p.Name == "Threshold").Value); // 文字は無視して、既定のまま
        Assert.Equal(1f, node.Mix);
    }

    // ---- 遅延 ----

    [Fact]
    public void ピッチシフトは_準備のあとに遅延を持ち_変わったと知らせる()
    {
        var info = EffectCatalog.All.Single(e => e.Key == "pitchshift");
        using var node = new EffectNode([], info.Create);
        var raised = 0;
        node.LatencyChanged += (_, _) => raised++;
        Assert.Equal(0, node.LatencySamples);

        node.Prepare(new EngineFormat(Rate, Block));

        Assert.True(node.LatencySamples > 0);
        Assert.Equal(1, raised);
        node.Prepare(new EngineFormat(Rate, Block));
        Assert.Equal(1, raised); // 同じ遅延なら、知らせない
    }

    [Fact]
    public void 遅延のないエフェクトは_遅延0()
    {
        using var node = Create("compressor");
        Assert.Equal(0, node.LatencySamples);
    }

    // ---- セッション ----

    [Fact]
    public void セッションに置いて_保存して読み戻せ_つまみが残る()
    {
        using var session = new GraphSession();
        var model = session.AddNode("fx.compressor", 0, 0, new JsonObject { ["params"] = new JsonObject { ["Threshold"] = -33.0 } });
        var document = session.Save();

        using var reopened = new GraphSession();
        reopened.Load(document);

        var node = Assert.IsType<EffectNode>(reopened.GetNode(model.Id));
        Assert.Equal(-33f, node.Parameters.Single(p => p.Name == "Threshold").Value);
        Assert.Equal(["in1", "in2", "out1", "out2"], reopened.Graph.FindNode(model.Id)!.Ports.Select(p => p.Id));
    }

    [Fact]
    public void 設定の変更は_履歴で元に戻せ_ノードは作り直さない()
    {
        using var session = new GraphSession();
        var model = session.AddNode("fx.delay", 0, 0);
        var node = session.GetNode(model.Id);
        var after = (JsonObject)model.Settings.DeepClone();
        after["params"] = new JsonObject { ["Delay"] = 500.0 };

        session.History.Execute(new NodeSettingsCommand(model.Id, model.Settings, after), session);

        Assert.Same(node, session.GetNode(model.Id)); // TryApplySettings が true なので、作り直さない
        Assert.Equal(500f, ((EffectNode)node!).Parameters.Single(p => p.Name == "Delay").Value);
        session.History.Undo(session);
        Assert.Equal(350f, ((EffectNode)session.GetNode(model.Id)!).Parameters.Single(p => p.Name == "Delay").Value); // 設定にない項目は、既定値になる
    }
}
