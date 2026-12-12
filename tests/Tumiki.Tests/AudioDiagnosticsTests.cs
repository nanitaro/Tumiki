// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Diagnostics;
using System.Text.Json.Nodes;
using NAudio.Wave;
using Tumiki.Audio.Diagnostics;
using Tumiki.Audio.Devices;
using Tumiki.Audio.Engine;
using Tumiki.Audio.Nodes;
using Tumiki.Audio.Session;
using Tumiki.Core.Devices;

namespace Tumiki.Tests;

public class AudioDiagnosticsTests
{
    static AudioDiagnostics Running()
    {
        var diagnostics = new AudioDiagnostics();
        diagnostics.Start(TimeSpan.Zero);
        return diagnostics;
    }

    [Fact]
    public void 通知タイムアウトの回数と経過を記録し_別の異常の後もバッファ短縮を案内する()
    {
        var diagnostics = Running();
        var source = diagnostics.Register(new object(), "排他出力テスト", 48000);
        source.RecordNotificationTimeout(TimeSpan.FromMilliseconds(1500));
        source.RecordNotificationTimeout(TimeSpan.FromMilliseconds(3000));
        source.Record(AudioDiagnosticKind.Underflow, 64);
        var snapshot = diagnostics.Snapshot();
        var entry = Assert.Single(snapshot.Entries, e => e.Kind == AudioDiagnosticKind.NotificationTimeout);
        Assert.Equal(2, entry.Count);
        Assert.Equal(3000, entry.NotificationGapMilliseconds);
        Assert.Equal(0, entry.Frames);
        Assert.Equal(3, snapshot.Count);
        Assert.Contains("バッファ長を短くしてください", snapshot.Summary);
        Assert.Contains("排他出力テスト", snapshot.Summary);
        Assert.Contains("最終通知からの経過 3000 ms", snapshot.Details);
        diagnostics.Stop();
        source.RecordNotificationTimeout(TimeSpan.FromMilliseconds(4500));
        Assert.Equal(2, Assert.Single(diagnostics.Snapshot().Entries,
            e => e.Kind == AudioDiagnosticKind.NotificationTimeout).Count);
        Assert.Equal(3000, Assert.Single(diagnostics.Snapshot().Entries,
            e => e.Kind == AudioDiagnosticKind.NotificationTimeout).NotificationGapMilliseconds);
    }

    [Fact]
    public void 入力不足と満杯を区別し_フレーム数と残量を記録する()
    {
        var diagnostics = Running();
        var input = new InputBus(2, 4, 8);
        input.Ring.Diagnostics = diagnostics.Register(input.Ring, "入力テスト", 48000);
        input.Ring.ReportUnderflow = true;
        input.Ring.Write(new float[4]); // 2 frames
        Assert.False(input.Pull(4));
        input.Ring.Write(new float[20]); // 10 frames; capacity 8
        var entries = diagnostics.Snapshot().Entries;
        var shortage = Assert.Single(entries, e => e.Kind == AudioDiagnosticKind.Underflow);
        Assert.Equal(1, shortage.Count);
        Assert.Equal(2, shortage.Frames);
        Assert.Equal(2, shortage.Available);
        Assert.Equal(8, shortage.Capacity);
        Assert.Equal(2, Assert.Single(entries, e => e.Kind == AudioDiagnosticKind.Overflow).Frames);
        Assert.Equal(2, diagnostics.Snapshot().Count);
    }

    [Fact]
    public void 出力の内部チャンク分割によって不足回数が重複しない()
    {
        var diagnostics = Running();
        var output = new OutputBus(2, 64, 12000);
        output.Ring.Diagnostics = diagnostics.Register(output.Ring, "出力テスト", 48000);
        output.Ring.ReportUnderflow = true;
        output.Ring.Write(new float[14]);
        var provider = new BusWaveProvider(output, WaveFormat.CreateIeeeFloatWaveFormat(48000, 2), null, 0);
        var bytes = new byte[10000 * 8];
        Assert.Equal(bytes.Length, provider.Read(bytes));
        var entry = Assert.Single(diagnostics.Snapshot().Entries);
        Assert.Equal(1, entry.Count);
        Assert.Equal(9993, entry.Frames);
        Assert.All(bytes, b => Assert.Equal(0, b));
    }

    [Fact]
    public void マスター出力は補充後に不足を判定する()
    {
        var diagnostics = Running();
        var output = new OutputBus(2, 64, 8192);
        output.Ring.Diagnostics = diagnostics.Register(output.Ring, "マスター", 48000);
        var provider = new BusWaveProvider(output, WaveFormat.CreateIeeeFloatWaveFormat(48000, 2),
            frames => { while (output.Ring.AvailableFrames < frames) output.Commit(64); }, 0);
        provider.Read(new byte[5000 * 8]);
        Assert.Equal(0, diagnostics.Snapshot().Count);
    }

    [Fact]
    public void 遅延調整の破棄と不足を区別する()
    {
        var diagnostics = Running();
        var input = new InputBus(1, 4, 20) { MaxLatencyFrames = 8 };
        input.Ring.Diagnostics = diagnostics.Register(input.Ring, "入力", 48000);
        input.Ring.ReportUnderflow = true;
        input.Ring.Write(new float[16]);
        Assert.True(input.Pull(4));
        var entry = Assert.Single(diagnostics.Snapshot().Entries);
        Assert.Equal(AudioDiagnosticKind.LatencyTrim, entry.Kind);
        Assert.Equal(8, entry.Frames);
        Assert.Equal(16, entry.Available);
    }

    [Fact]
    public void 起動時を別集計し_停止後は結果を保持して更新しない()
    {
        var diagnostics = new AudioDiagnostics();
        var source = diagnostics.Register(new object(), "入力", 48000);
        source.Record(AudioDiagnosticKind.Underflow, 1); // before start
        diagnostics.Start(TimeSpan.FromHours(1));
        source.Record(AudioDiagnosticKind.Underflow, 8);
        Assert.Equal(0, diagnostics.Snapshot().Count);
        Assert.Equal(1, diagnostics.Snapshot().StartupCount);
        diagnostics.Stop();
        source.Record(AudioDiagnosticKind.Underflow, 8);
        Assert.Equal(1, diagnostics.Snapshot().StartupCount);
        Assert.Contains("起動時", diagnostics.Snapshot().Summary);
    }

    [Fact]
    public void 並行する通知で回数とフレーム数を失わない()
    {
        var diagnostics = Running();
        var source = diagnostics.Register(new object(), "入力", 48000);
        Parallel.For(0, 10000, _ => source.Record(AudioDiagnosticKind.Discontinuity, 2));
        var entry = Assert.Single(diagnostics.Snapshot().Entries);
        Assert.Equal(10000, entry.Count);
        Assert.Equal(20000, entry.Frames);
    }

    [Theory]
    [InlineData(AudioApi.WasapiLoopback, false)]
    [InlineData(AudioApi.WasapiProcessLoopback, false)]
    [InlineData(AudioApi.WasapiShared, true)]
    [InlineData(AudioApi.Asio, true)]
    public void ループバックの無音待機を不足と誤判定しない(AudioApi api, bool expectedShortage)
    {
        var diagnostics = Running();
        using var device = new FakeDevice(api);
        device.ConfigureDiagnostics(diagnostics, 48000);
        device.Input!.Pull(4);
        device.NotifyDiscontinuity();
        var entries = diagnostics.Snapshot().Entries;
        Assert.Equal(expectedShortage, entries.Any(e => e.Kind == AudioDiagnosticKind.Underflow));
        Assert.Single(entries, e => e.Kind == AudioDiagnosticKind.Discontinuity);
    }

    [Fact]
    public void ブロックが遅いだけでは処理時間超過と数えず_最大処理時間は記録する()
    {
        // 1 ブロック (1 フレーム) の長さは超えても、コールバックの締め切りに間に合えば音は切れない。
        var diagnostics = Running();
        var engine = new AudioEngine { Diagnostics = diagnostics.Register(new object(), "エンジン", 48000) };
        engine.SetHook(new SlowHook());
        engine.ProcessBlock(1, 48000);
        var entry = Assert.Single(diagnostics.Snapshot().Entries);
        Assert.Equal(AudioDiagnosticKind.ProcessingOverrun, entry.Kind);
        Assert.Equal(0, entry.Count);
        Assert.True(entry.MaxProcessingMilliseconds >= 2);
    }

    [Fact]
    public void コールバックの締め切りに遅れたときだけ処理時間超過と数える()
    {
        var diagnostics = Running();
        var engine = new AudioEngine { Diagnostics = diagnostics.Register(new object(), "エンジン", 48000) };
        // 480 フレーム (10 ms) を求められ、5 ms で用意できた: 間に合っている。
        engine.ObserveCallback(Stopwatch.Frequency / 200, 480, 48000);
        Assert.Empty(diagnostics.Snapshot().Entries);
        // 20 ms かかった: 遅れた。
        engine.ObserveCallback(Stopwatch.Frequency / 50, 480, 48000);
        var entry = Assert.Single(diagnostics.Snapshot().Entries);
        Assert.Equal(AudioDiagnosticKind.ProcessingOverrun, entry.Kind);
        Assert.Equal(1, entry.Count);
    }

    [Fact]
    public void 新しい診断セッションで累計をリセットし_既存結果は保持する()
    {
        using var session = new GraphSession();
        var previous = session.Diagnostics;
        previous.Start(TimeSpan.Zero);
        previous.Register(new object(), "入力", 48000).Record(AudioDiagnosticKind.Underflow, 256);
        session.Stop();
        Assert.Equal(1, session.Diagnostics.Snapshot().Count);
        // 存在しないマスターでも開始操作で新しい集計に切り替わる。
        session.ApplySettings(new AudioSettings { MasterDevice = new(AudioApi.Asio, "missing-diagnostics-test", "missing") });
        Assert.False(session.Start());
        Assert.NotSame(previous, session.Diagnostics);
        Assert.Equal(0, session.Diagnostics.Snapshot().Count);
        Assert.Equal(1, previous.Snapshot().Count);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void 録音バッファ満杯をノード名付きで報告し_グループ内にも伝える(bool grouped)
    {
        var previousRate = NodeFactoryContext.SampleRate;
        NodeFactoryContext.SampleRate = 48000;
        try
        {
            using var session = new GraphSession();
            var model = session.AddNode(FileRecorderNode.TypeId, 0, 0,
                new JsonObject { ["armed"] = true, ["followTransport"] = false }, "録音テスト");
            if (grouped) model = session.Group([model.Id], "グループテスト");
            var node = session.GetNode(model.Id)!;
            const int frames = 480001; // 録音リングの10秒分を1フレーム超える要求。
            node.Prepare(new(48000, frames));
            var diagnostics = Running();
            ((IAudioDiagnosticsAwareNode)node).SetAudioDiagnostics(diagnostics, model.Name);
            node.Process(new ProcessContext(grouped ? 0 : 2, 0, 0, 0, frames)
                { Frames = frames, SampleRate = 48000 });
            var entry = Assert.Single(diagnostics.Snapshot().Entries);
            Assert.Equal(AudioDiagnosticKind.Overflow, entry.Kind);
            Assert.Equal(1, entry.Count);
            Assert.Equal(1, entry.Frames);
            Assert.Contains("録音テスト", entry.Source);
            if (grouped) Assert.Contains("グループテスト", entry.Source);
            session.Stop(); // 空の保存先によるエラー・破棄を含め、意図的な排出は加算しない。
            Assert.Equal(1, diagnostics.Snapshot().Count);
        }
        finally { NodeFactoryContext.SampleRate = previousRate; }
    }

    sealed class SlowHook : IBlockHook
    {
        public void BeginBlock(int frames, long timestamp) => Thread.SpinWait(1);
        public void EndBlock(int frames)
        {
            var start = Stopwatch.GetTimestamp();
            while (Stopwatch.GetElapsedTime(start).TotalMilliseconds < 2) Thread.SpinWait(100);
        }
    }

    sealed class FakeDevice : OpenAudioDevice
    {
        public FakeDevice(AudioApi api) : base(new(api, "fake", "テスト")) => Input = new(1, 4, 8);
        public override void Start() { }
        public override void Dispose() { }
        public void NotifyDiscontinuity() => DriverDiagnostics!.Record(AudioDiagnosticKind.Discontinuity);
    }
}
