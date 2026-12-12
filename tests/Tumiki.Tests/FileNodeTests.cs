// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Text.Json.Nodes;
using NAudio.Wave;
using Tumiki.Audio.Engine;
using Tumiki.Audio.Nodes;

namespace Tumiki.Tests;

/// <summary>ファイル再生・録音のノード。ファイルは、テストの出力先の下の、このテスト専用のフォルダに作って、終わったら消す。</summary>
public sealed class FileNodeTests : IDisposable
{
    readonly string _folder;

    public FileNodeTests()
    {
        _folder = Path.Combine(AppContext.BaseDirectory, "FileNodeTests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_folder);
        NodeFactoryContext.SampleRate = 48000;
    }

    public void Dispose()
    {
        if (Directory.Exists(_folder) && Path.GetFullPath(_folder).StartsWith(AppContext.BaseDirectory, StringComparison.OrdinalIgnoreCase))
            Directory.Delete(_folder, recursive: true);
    }

    /// <summary>モノラル、24000 Hz、1 秒のサイン波 (振幅 0.5) の WAV を作る。</summary>
    string MakeWav()
    {
        var path = Path.Combine(_folder, "tone.wav");
        using var writer = new WaveFileWriter(path, WaveFormat.CreateIeeeFloatWaveFormat(24000, 1));
        var samples = new float[24000];
        for (int i = 0; i < samples.Length; i++) samples[i] = 0.5f * MathF.Sin(2 * MathF.PI * 440 * i / 24000f);
        writer.WriteSamples(samples, 0, samples.Length);
        return path;
    }

    static bool WaitFor(Func<bool> condition, int timeoutMs = 10000)
    {
        var end = Environment.TickCount64 + timeoutMs;
        while (!condition() && Environment.TickCount64 < end) Thread.Sleep(20);
        return condition();
    }

    static ProcessContext Context(int audioIn, int audioOut, TransportState transport) =>
        new(audioIn, audioOut, 0, 0, 480) { Frames = 480, SampleRate = 48000, Transport = transport };

    static float Peak(ProcessContext c) => c.AudioOutputs.SelectMany(b => b.Take(c.Frames)).Select(Math.Abs).Max();

    static TransportState At(long samples, bool playing = true) => TransportState.Default with { IsPlaying = playing, PositionSamples = samples };

    [Fact]
    public void 再生は_読み込み後に_トランスポートの位置の音を出し_停止中は無音()
    {
        using var node = new FilePlayerNode(new JsonObject { ["path"] = MakeWav() });
        node.Prepare(new EngineFormat(48000, 480));
        Assert.True(WaitFor(() => node.Status.Contains("秒")), node.Status);

        var playing = Context(0, 2, At(1000));
        node.Process(playing);
        Assert.InRange(Peak(playing), 0.4f, 0.55f);
        Assert.Equal(playing.AudioOutputs[0][100], playing.AudioOutputs[1][100]); // モノラルは両方に出る

        var stopped = Context(0, 2, At(1000, playing: false));
        node.Process(stopped);
        Assert.Equal(0f, Peak(stopped));
    }

    [Fact]
    public void 再生は_最後を過ぎたら無音で_ループなら先頭に戻る()
    {
        var path = MakeWav();
        using var once = new FilePlayerNode(new JsonObject { ["path"] = path });
        using var looped = new FilePlayerNode(new JsonObject { ["path"] = path, ["loop"] = true });
        foreach (var node in new[] { once, looped }) node.Prepare(new EngineFormat(48000, 480));
        Assert.True(WaitFor(() => once.Status.Contains("秒") && looped.Status.Contains("秒")));

        // 24000 Hz の 1 秒は、48000 Hz では 48000 フレーム。その先を再生する
        var a = Context(0, 2, At(60000));
        once.Process(a);
        Assert.Equal(0f, Peak(a));
        var b = Context(0, 2, At(60000));
        looped.Process(b);
        Assert.True(Peak(b) > 0.3f);
    }

    [Fact]
    public void トランスポートに合わせない再生は_エンジンを開始し直すたびに先頭から流れる()
    {
        using var node = new FilePlayerNode(new JsonObject { ["path"] = MakeWav(), ["followTransport"] = false });
        node.Prepare(new EngineFormat(48000, 480));
        Assert.True(WaitFor(() => node.Status.Contains("秒")), node.Status);

        // 1 ブロック目 (先頭)。続けて、数ブロック進める
        var first = Context(0, 2, At(0, playing: false));
        node.Process(first);
        var firstSamples = first.AudioOutputs[0].Take(480).ToArray();
        Assert.True(Peak(first) > 0.3f);
        for (int i = 0; i < 10; i++) node.Process(Context(0, 2, At(0, playing: false)));

        // 止めて開始し直した (Prepare) あとの 1 ブロック目は、最初と同じ (先頭から)
        node.Prepare(new EngineFormat(48000, 480));
        var again = Context(0, 2, At(0, playing: false));
        node.Process(again);
        Assert.Equal(firstSamples, again.AudioOutputs[0].Take(480).ToArray());
    }

    [Fact]
    public void トランスポートに合わせない再生は_最後まで流れて無音になっても_開始し直すとまた鳴る()
    {
        using var node = new FilePlayerNode(new JsonObject { ["path"] = MakeWav(), ["followTransport"] = false });
        node.Prepare(new EngineFormat(48000, 480));
        Assert.True(WaitFor(() => node.Status.Contains("秒")), node.Status);

        // 24000 Hz の 1 秒は、48000 Hz では 48000 フレーム (100 ブロック)。その先まで流す
        for (int i = 0; i < 110; i++) node.Process(Context(0, 2, At(0, playing: false)));
        var finished = Context(0, 2, At(0, playing: false));
        node.Process(finished);
        Assert.Equal(0f, Peak(finished));

        node.Prepare(new EngineFormat(48000, 480));
        var restarted = Context(0, 2, At(0, playing: false));
        node.Process(restarted);
        Assert.True(Peak(restarted) > 0.3f);
    }

    [Fact]
    public void 再生は_読めないファイルでも落ちず_理由を出す()
    {
        using var node = new FilePlayerNode(new JsonObject { ["path"] = Path.Combine(_folder, "ない.wav") });
        Assert.True(WaitFor(() => node.Status.StartsWith("読み込めません")), node.Status);
        var ctx = Context(0, 2, At(0));
        node.Process(ctx);
        Assert.Equal(0f, Peak(ctx));
    }

    [Fact]
    public void 録音は_再生中だけ録り_音が止まるとファイルを閉じ_次は別のファイルに録る()
    {
        var path = Path.Combine(_folder, "take.wav");
        using var node = new FileRecorderNode(new JsonObject { ["path"] = path, ["armed"] = true });
        node.Prepare(new EngineFormat(48000, 480));

        void Record(int blocks, bool playing)
        {
            for (int i = 0; i < blocks; i++)
            {
                var ctx = Context(2, 0, At(0, playing));
                Array.Fill(ctx.AudioInputs[0], 0.5f);
                Array.Fill(ctx.AudioInputs[1], -0.25f);
                node.Process(ctx);
            }
        }

        Record(50, playing: false); // 停止中は録らない
        Thread.Sleep(300);
        Assert.False(File.Exists(path));

        Record(100, playing: true); // 1 秒
        Assert.True(WaitFor(() => node.Status == "停止中" && File.Exists(path)), node.Status);
        using (var reader = new AudioFileReader(path))
        {
            Assert.Equal(2, reader.WaveFormat.Channels);
            Assert.Equal(48000, reader.WaveFormat.SampleRate);
            Assert.Equal(48000, reader.Length / reader.WaveFormat.BlockAlign);
            var first = new float[2];
            Assert.Equal(2, reader.Read(first));
            Assert.Equal(0.5f, first[0]);
            Assert.Equal(-0.25f, first[1]);
        }

        Record(10, playing: true); // 2 回目は、上書きせずに別のファイル
        Assert.True(WaitFor(() => File.Exists(Path.Combine(_folder, "take_2.wav")) && node.Status == "停止中"), $"状態: {node.Status} / 落とした: {node.DroppedFrames} / ファイル: {string.Join(", ", Directory.GetFiles(_folder).Select(Path.GetFileName))}");
        Assert.Equal(0, node.DroppedFrames);
    }

    [Fact]
    public void 録音は_録音するを切っていれば何も書かない()
    {
        var path = Path.Combine(_folder, "off.wav");
        using var node = new FileRecorderNode(new JsonObject { ["path"] = path });
        node.Prepare(new EngineFormat(48000, 480));
        for (int i = 0; i < 20; i++) node.Process(Context(2, 0, At(0)));
        Thread.Sleep(300);
        Assert.False(File.Exists(path));
    }
}
