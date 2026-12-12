// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Text.Json.Nodes;
using Tumiki.Audio.Engine;
using Tumiki.Audio.Nodes;

namespace Tumiki.Tests;

public class AnalyzerTests
{
    [Fact]
    public void 音はそのまま通し_最新の音をチャンネルごとに読める()
    {
        var node = new AnalyzerNode(new JsonObject());
        node.Prepare(new EngineFormat(48000, 100));
        var ctx = new ProcessContext(2, 2, 0, 0, 100) { Frames = 100, SampleRate = 48000 };
        // リングを 1 周以上させて、境目をまたいで読めることも確かめる
        var blocks = AnalyzerNode.RingLength / 100 + 3;
        for (int b = 0; b < blocks; b++)
        {
            for (int f = 0; f < 100; f++)
            {
                ctx.AudioInputs[0][f] = b * 100 + f;
                ctx.AudioInputs[1][f] = -(b * 100 + f);
            }
            node.Process(ctx);
        }
        Assert.Equal(ctx.AudioInputs[0], ctx.AudioOutputs[0]);
        Assert.Equal(ctx.AudioInputs[1], ctx.AudioOutputs[1]);

        var latest = new float[300];
        node.CopyLatest(AnalyzerChannel.Left, latest);
        var last = blocks * 100 - 1;
        Assert.Equal(Enumerable.Range(last - 299, 300).Select(i => (float)i), latest);
        node.CopyLatest(AnalyzerChannel.Right, latest);
        Assert.Equal(-(float)last, latest[^1]);
        node.CopyLatest(AnalyzerChannel.Mix, latest);
        Assert.All(latest, s => Assert.Equal(0f, s));
    }

    [Fact]
    public void まだたまっていない分は0になる()
    {
        var node = new AnalyzerNode(new JsonObject());
        var ctx = new ProcessContext(2, 2, 0, 0, 10) { Frames = 10, SampleRate = 48000 };
        Array.Fill(ctx.AudioInputs[0], 1f);
        node.Process(ctx);

        var latest = new float[20];
        node.CopyLatest(AnalyzerChannel.Left, latest);
        Assert.All(latest.Take(10), s => Assert.Equal(0f, s));
        Assert.All(latest.Skip(10), s => Assert.Equal(1f, s));
    }

    [Fact]
    public void スペクトラムは_サインの周波数のビンに_ほぼ0dBのピークを出す()
    {
        const int size = 4096, rate = 48000;
        var samples = Enumerable.Range(0, size).Select(i => (float)Math.Sin(2 * Math.PI * 1000 * i / rate)).ToArray();
        var db = new float[size / 2];

        new SpectrumCalculator(size).Compute(samples, db);

        var peak = Array.IndexOf(db, db.Max());
        Assert.Equal(85, peak); // 1000 × 4096 / 48000 = 85.3
        Assert.InRange(db[peak], -2f, 0.5f);
        // 離れたところは十分に小さい
        Assert.True(db[400] < -80, $"漏れが大きい ({db[400]:F1} dB)");
    }

    [Fact]
    public void FFTの長さより短いサンプルは_はっきりした例外にする()
    {
        // 前は、範囲外の例外で描画の中から落ちていた (波形の表示の配列を、スペクトラムに渡していた)
        var calculator = new SpectrumCalculator(4096);
        var error = Assert.Throws<ArgumentException>(() => calculator.Compute(new float[1920], new float[2048]));
        Assert.Equal("samples", error.ParamName);
    }

    [Fact]
    public void 列にまとめると_対数の周波数軸の位置にピークが来る()
    {
        const int size = 4096, rate = 48000;
        var samples = Enumerable.Range(0, size).Select(i => (float)Math.Sin(2 * Math.PI * 1000 * i / rate)).ToArray();
        var db = new float[size / 2];
        new SpectrumCalculator(size).Compute(samples, db);
        var columns = new float[256];

        SpectrumCalculator.ToColumns(db, rate, columns);

        var peak = Array.IndexOf(columns, columns.Max());
        var expected = Math.Log10(1000 / 20.0) / Math.Log10(24000 / 20.0) * 256;
        Assert.InRange(peak, expected - 2, expected + 2);
        Assert.DoesNotContain(columns, float.IsNegativeInfinity);
    }

    [Fact]
    public void 波形のトリガーは_表示幅が取れるいちばん新しい立ち上がりを選ぶ()
    {
        // 周期 100 サンプルのサイン。立ち上がりは 0, 100, 200, ... (sin が負から 0 以上になる位置)
        var samples = Enumerable.Range(0, 1000).Select(i => (float)Math.Sin(2 * Math.PI * (i + 0.5) / 100)).ToArray();

        var start = ScopeTrigger.Find(samples, 250);

        Assert.True(start <= 750);
        Assert.True(samples[start - 1] < 0 && samples[start] >= 0);
        Assert.True(start > 650, $"いちばん新しい立ち上がりではない ({start})");

        // 立ち上がりがなければ、末尾から表示幅の位置
        Assert.Equal(750, ScopeTrigger.Find(new float[1000], 250));
    }
}
