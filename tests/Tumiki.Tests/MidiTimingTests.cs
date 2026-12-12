// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Diagnostics;
using System.Collections.Concurrent;
using NAudio.Midi;
using NAudio.Wave;
using Tumiki.Audio.Devices;
using Tumiki.Audio.Diagnostics;

namespace Tumiki.Tests;

[Collection("Plugins")]
public class MidiTimingTests
{
    [Theory]
    [InlineData(48000, 2048, 500, 2)] // DirectSound
    [InlineData(48000, 2048, 500, 3)] // WinMM
    [InlineData(48000, 512, 20, 2)]
    [InlineData(96000, 2048, 500, 2)]
    [InlineData(48000, 32, 20, 3)]
    public void まとめ生成でも発音間隔とノート長をサンプル位置で保つ(int rate, int block, int milliseconds, int buffers)
    {
        var packet = rate * milliseconds / 1000;
        var clock = new MidiRenderClock(rate, packet * buffers + block);
        var origin = Stopwatch.Frequency * 10;
        clock.Start(origin);
        long tick = origin;
        using var fake = new FakeInput();
        using var input = new MidiInputDevice(new(Tumiki.Core.Devices.MidiApi.WinMM, "fake", "fake"), fake, () => tick);
        var expected = new List<(byte Status, int Note, long Sample)>();
        for (int note = 40; note < 60; note++)
        {
            int onMs = 25 + (note - 40) * 100;
            expected.Add((0x90, note, clock.DelayFrames + onMs * (long)rate / 1000));
            expected.Add((0x80, note, clock.DelayFrames + (onMs + 50) * (long)rate / 1000));
        }
        var actual = new List<(byte Status, int Note, long Sample)>();
        long rendered = 0;
        int received = 0;
        var diagnostics = new AudioDiagnostics();
        diagnostics.Start(TimeSpan.Zero);
        input.Diagnostics = diagnostics.Register(input, "MIDI入力", rate);
        for (long now = 0; now < rate * 5L; now += packet)
        {
            while (received < expected.Count && expected[received].Sample - clock.DelayFrames <= now)
            {
                var message = expected[received++];
                tick = origin + (long)Math.Round((message.Sample - clock.DelayFrames) * (double)Stopwatch.Frequency / rate);
                fake.Short(message.Status | message.Note << 8 | 100 << 16);
            }
            // 最初に全キューを満たし、以後1パケットずつ補充する実際の出力要求を模擬する。
            long limit = now + packet * buffers;
            while (rendered < limit)
            {
                input.Drain(block, rendered, clock);
                foreach (var message in input.Block.Messages)
                {
                    Assert.InRange(message.Offset, 0, block - 1);
                    actual.Add((message.Status, message.Data1, rendered + message.Offset));
                }
                rendered += block;
            }
        }
        Assert.Equal(expected, actual);
        Assert.Equal(0, diagnostics.Snapshot().Count);
    }

    [Fact]
    public void ブロック境界の未来イベントとSysExを保持し_同時刻の順序を保つ()
    {
        long tick = Stopwatch.Frequency;
        var clock = new MidiRenderClock(48000, 512);
        clock.Start(tick);
        using var fake = new FakeInput();
        using var input = new MidiInputDevice(new(Tumiki.Core.Devices.MidiApi.WinMM, "fake", "fake"), fake, () => tick);
        fake.Short(0xB0 | 7 << 8 | 100 << 16);
        fake.SysEx([0xF0, 0x7E, 0x7F, 0x09, 0x01, 0xF7]);
        fake.Short(0x90 | 60 << 8 | 100 << 16);
        input.Drain(512, 0, clock);
        Assert.Equal(0, input.Block.Count);
        input.Drain(512, 512, clock);
        Assert.Equal(3, input.Block.Count);
        var messages = input.Block.Messages.ToArray();
        Assert.Equal(0xB0, messages[0].Status);
        Assert.True(messages[1].IsSysEx);
        Assert.Equal(0x90, messages[2].Status);
        Assert.Equal([0xF0, 0x7E, 0x7F, 0x09, 0x01, 0xF7], input.Block.GetSysEx(messages[1]).ToArray());
        Assert.All(messages, m => Assert.Equal(0, m.Offset));
        input.Drain(512, 1024, clock);
        Assert.Equal(0, input.Block.Count);
    }

    [Fact]
    public void 間に合わないイベントは先頭で処理し_回数と最大遅延を報告する()
    {
        long tick = Stopwatch.Frequency;
        var clock = new MidiRenderClock(48000, 0);
        clock.Start(tick);
        using var fake = new FakeInput();
        using var input = new MidiInputDevice(new(Tumiki.Core.Devices.MidiApi.WinMM, "fake", "fake"), fake, () => tick);
        var diagnostics = new AudioDiagnostics();
        diagnostics.Start(TimeSpan.Zero);
        input.Diagnostics = diagnostics.Register(input, "MIDI入力", 48000);
        fake.Short(0x90 | 60 << 8 | 100 << 16);
        input.Drain(512, 480, clock);
        Assert.Equal(0, input.Block.Messages[0].Offset);
        fake.Short(0x80 | 60 << 8);
        input.Drain(512, 1440, clock);
        var entry = Assert.Single(diagnostics.Snapshot().Entries);
        Assert.Equal(AudioDiagnosticKind.MidiLate, entry.Kind);
        Assert.Equal(2, entry.Count);
        Assert.Equal(1440, entry.MaxFrames);
        Assert.Contains("最大遅延 30.00 ms", diagnostics.Snapshot().Details);
    }

    [Fact]
    public void 予約キュー満杯を診断し_解放後にもSysExを受け取れる()
    {
        long tick = Stopwatch.Frequency;
        var clock = new MidiRenderClock(48000, 48000);
        clock.Start(tick);
        using var fake = new FakeInput();
        using var input = new MidiInputDevice(new(Tumiki.Core.Devices.MidiApi.WinMM, "fake", "fake"), fake, () => tick);
        var diagnostics = new AudioDiagnostics();
        diagnostics.Start(TimeSpan.Zero);
        input.Diagnostics = diagnostics.Register(input, "MIDI入力", 48000);
        for (int i = 0; i < 4096; i++) fake.Short(0x90 | 60 << 8 | 100 << 16);
        // キューが満杯でもSysEx本体リングの空きを消費しない。
        for (int i = 0; i < 50000; i++) fake.SysEx([0xF0, 0x7E, 0x7F, 0x09, 0x01, 0xF7]);
        Assert.Equal(50000, input.Overflows);
        input.Drain(512, 48000, clock);
        Assert.True(input.Block.Count > 0);
        fake.SysEx([0xF0, 0x7E, 0x7F, 0x09, 0x01, 0xF7]);
        input.Drain(512, 48512, clock);
        Assert.Single(input.Block.Messages.ToArray(), m => m.IsSysEx);
        Assert.Contains(diagnostics.Snapshot().Entries, e => e.Kind == AudioDiagnosticKind.MidiOverflow);
    }

    [Fact]
    public void ASIO型では入力の遅れが約1ブロックまで縮み_遅れたイベントを出さない()
    {
        // 1 回のコールバックで 1 ブロックだけ作る (先読みがほとんどない)。初期値は、今までの式 (キュー 2 × 256 + 2 ブロック)。
        var result = Simulate(48000, block: 256, period: 256, queue: 256, initialDelay: 1024, ppm: 0, seconds: 10);
        Assert.Equal(0, result.Late);
        Assert.InRange(result.Clock.DelayFrames, 256, 256 + 24 + 2);
        Assert.True(result.MaxSpacingError <= 12, $"間隔のずれ {result.MaxSpacingError} フレーム");
        // 開始時の充填 (先読みが 0 から始まる) を、ずれの基準に入れない
        Assert.True(result.FinalPlayErrorMilliseconds < 1, $"送信時刻と音のずれ {result.FinalPlayErrorMilliseconds:F2} ms");
    }

    [Fact]
    public void WASAPI型のまとめ生成でも遅れを初期値より縮め_遅れたイベントを出さない()
    {
        // 最初にキュー (20 ms) を満たし、そのあとは 10 ms ごとに、ブロックの端数を切り上げてまとめて作る。
        var result = Simulate(48000, block: 256, period: 480, queue: 960, initialDelay: 960 + 512, ppm: 0, seconds: 10);
        Assert.Equal(0, result.Late);
        Assert.True(result.Clock.DelayFrames < 960 + 512, $"遅れ {result.Clock.DelayFrames} フレーム");
        Assert.True(result.Clock.DelayFrames >= 960, $"遅れ {result.Clock.DelayFrames} フレーム");
        Assert.True(result.MaxSpacingError <= 12, $"間隔のずれ {result.MaxSpacingError} フレーム");
    }

    [Theory]
    [InlineData(100)]
    [InlineData(-100)]
    public void デバイスの時計がずれても遅れがたまらず_出力の送信時刻も音に合わせる(double ppm)
    {
        // 100 ppm のずれは、補正しなければ 1 時間で 360 ms になる。
        var result = Simulate(48000, block: 256, period: 480, queue: 960, initialDelay: 960 + 512, ppm, seconds: 3600);
        Assert.Equal(0, result.Late);
        Assert.InRange(result.Clock.LatencyFrames, 900, 960 + 512);
        Assert.True(result.FinalPlayErrorMilliseconds < 3, $"送信時刻と音のずれ {result.FinalPlayErrorMilliseconds:F2} ms");
    }

    [Theory]
    [InlineData(1.5, true)]   // 基準を取る窓 (開始後 1〜2 秒) の中で、一時的に落ち込む
    [InlineData(1.5, false)]
    [InlineData(30.0, true)]  // 落ち着いたあとで落ち込む
    [InlineData(30.0, false)]
    public void 処理が一時的に乱れても_遅れがマイナスにならず_送信時刻も音に合う(double dipAt, bool recovers)
    {
        // 実機 (WASAPI 共有、96 kHz、ブロック 512) で、パッチを素早く切り替えたあと、表示が -31.7 ms になった。
        var result = Simulate(96000, block: 512, period: 960, queue: 1920, initialDelay: 1920 + 1024, ppm: 0, seconds: 60,
            dipAt, dipSeconds: 0.035, dipRecovers: recovers);
        // 表示 (LatencyFrames) は 0 未満を出さないので、元の値で確かめる
        var latencyMs = (result.Clock.DelayFrames - result.Clock.DriftFrames) * 1000.0 / 96000;
        Assert.True(latencyMs >= 0, $"遅れ {latencyMs:F1} ms (Delay {result.Clock.DelayFrames}, Drift {result.Clock.DriftFrames:F0}、送信時刻と音のずれ {result.FinalPlayErrorMilliseconds:F2} ms)");
        Assert.True(result.FinalPlayErrorMilliseconds < 3, $"送信時刻と音のずれ {result.FinalPlayErrorMilliseconds:F2} ms");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)] // 直す前の動き (再現の確認)
    public void 最初のバッファを埋めるのが遅くても_遅れの表示が0に張り付かず_送信時刻も音に合う(bool rebase)
    {        // 実機 (WASAPI 共有、192 kHz、ブロック 32、バッファ 4350 フレーム、S-MU2000) で、最初のバッファを埋め終えるまでに 82 ms かかり、
        // 先読みが -66 ms になって、表示の遅れが 22 ms から 0 へ下がった。
        var result = SimulateLatency(192000, block: 32, period: 1920, queue: 4350, initialDelay: 4350 + 64, ppm: 0, seconds: 20,
            lowLatency: false, startDelaySeconds: 0.082, rebase: rebase, blockSeconds: 10e-6);
        var shownMs = (result.Clock.DelayFrames - result.Clock.DriftFrames) * 1000.0 / 192000;
        var maxActualMs = result.MaxLatency * 1000.0 / 192000;
        if (!rebase)
        {
            Assert.True(shownMs < 0, $"直す前は、表示の遅れがマイナスになるはず ({shownMs:F1} ms)");
            return;
        }
        Assert.Equal(0, result.Late);
        // 表示は、実際の遅れ (届いてから鳴るまでの最大) とほぼ同じ
        Assert.True(Math.Abs(shownMs - maxActualMs) < 1.5, $"表示 {shownMs:F1} ms、実際の最大 {maxActualMs:F1} ms");
        Assert.True(result.FinalPlayErrorMilliseconds < 3, $"送信時刻と音のずれ {result.FinalPlayErrorMilliseconds:F2} ms");
    }

    /// <summary>
    /// 出力のコールバックを仮想の時刻でまねて、MIDI 入力のイベントを流す。デバイスは、PC の時計に対して ppm だけ速く (遅く) 進む。
    /// コールバックのたびに、再生済みの位置 + queue まで、block ずつまとめて作る。
    /// </summary>
    /// <param name="dipAt">この時刻 (秒) の最初のコールバックを、dipSeconds だけ遅らせる (処理の乱れ)。負なら遅らせない。</param>
    /// <param name="dipRecovers">
    /// true: デバイスはたまっていた音で鳴り続け、次のコールバックから元の間隔に戻る (先読みが一時的に落ち込んで、戻る)。
    /// false: デバイスも止まり、以後のコールバックがすべて遅れる (先読みが減ったまま)。
    /// </param>
    static (int Late, MidiRenderClock Clock, long MaxSpacingError, double FinalPlayErrorMilliseconds) Simulate(
        int rate, int block, int period, int queue, int initialDelay, double ppm, double seconds,
        double dipAt = -1, double dipSeconds = 0, bool dipRecovers = true)
    {
        var result = SimulateLatency(rate, block, period, queue, initialDelay, ppm, seconds, lowLatency: false, dipAt, dipSeconds, dipRecovers);
        return (result.Late, result.Clock, result.MaxSpacingError, result.FinalPlayErrorMilliseconds);
    }

    /// <summary>
    /// Simulate と同じ。加えて、落ち着いたあと (開始 3 秒以降) のイベントの遅れ (届いてから、置いたサンプル位置まで。フレーム) の最小・平均・最大を返す。
    /// </summary>
    /// <param name="startDelaySeconds">
    /// デバイスが、最初のブロックを作り始めてから鳴り始めるまでの時間 (最初のバッファを埋めるのに時間がかかったとき)。
    /// 0 なら、最初のコールバックの時刻に鳴り始める (これまでの見方)。
    /// </param>
    /// <param name="rebase">最初のコールバックを終えたところで、時計の基準を鳴り始める時刻に置き直す (DeviceSet と同じ)。</param>
    static (int Late, MidiRenderClock Clock, long MaxSpacingError, double FinalPlayErrorMilliseconds, double MinLatency, double MeanLatency, double MaxLatency)
        SimulateLatency(int rate, int block, int period, int queue, int initialDelay, double ppm, double seconds, bool lowLatency,
        double dipAt = -1, double dipSeconds = 0, bool dipRecovers = true,
        double startDelaySeconds = 0, bool rebase = true, double blockSeconds = 20e-6)
    {
        var frequency = (double)Stopwatch.Frequency;
        var deviceRate = rate * (1 + ppm * 1e-6);
        long origin = Stopwatch.Frequency * 10;
        long tick = origin;
        var clock = new MidiRenderClock(rate, initialDelay);
        using var fake = new FakeInput();
        using var input = new MidiInputDevice(new(Tumiki.Core.Devices.MidiApi.WinMM, "fake", "fake"), fake, () => tick);
        var diagnostics = new AudioDiagnostics();
        diagnostics.Start(TimeSpan.Zero);
        input.Diagnostics = diagnostics.Register(input, "MIDI入力", rate);
        input.LowLatency = lowLatency;
        double minLatency = double.MaxValue, maxLatency = double.MinValue, sumLatency = 0;
        int latencyCount = 0;

        // 37.3 ms ごとに届く (ブロックの境界とそろわない間隔)。
        var eventInterval = (long)(0.0373 * frequency);
        long nextEvent = origin + eventInterval / 3;
        var sent = new Queue<long>();
        long rendered = 0, previousPlaced = -1, previousSent = 0, maxSpacingError = 0;
        bool started = false;
        double playError = 0;
        long dipTicks = (long)(dipSeconds * frequency), shift = 0;
        long stoppedFrom = long.MaxValue; // デバイスが止まったときの再生位置。ここから先の音は、止まった分だけ遅れて鳴る
        bool dipped = dipAt < 0;
        // 鳴り始めの遅れ。2 回目からのコールバックと、実際に鳴る時刻が、この分だけ後になる (最初のコールバックは origin)。
        long startDelay = (long)(startDelaySeconds * frequency);
        for (long n = 0; ; n++)
        {
            long callback = origin + shift + (n > 0 ? startDelay : 0) + (long)Math.Round(n * period / deviceRate * frequency);
            if (callback - origin > seconds * frequency) break;
            if (!dipped && callback - origin >= dipAt * frequency)
            {
                dipped = true;
                if (dipRecovers)
                {
                    callback += dipTicks;
                }
                else
                {
                    shift = dipTicks;
                    callback += dipTicks;
                    stoppedFrom = n * period;
                }
            }
            long played = n * period;
            int k = 0;
            while (rendered < played + queue)
            {
                // まとめて作るブロックも、処理の時間の分だけ少しずつ後になる。
                long timestamp = callback + k++ * (long)(frequency * blockSeconds);
                // イベントは、コールバックの処理中にも届く (コールバックの時刻にまとめて渡すと、処理中に届いたものが次のコールバックまで
                // 渡されず、ブロックが細かく処理の時間が長いとき (192 kHz・32 フレーム) に、遅延として数えられた)。
                while (nextEvent <= timestamp)
                {
                    tick = nextEvent;
                    fake.Short(0x90 | 60 << 8 | 100 << 16);
                    sent.Enqueue(nextEvent);
                    nextEvent += eventInterval;
                }
                if (!started)
                {
                    clock.Start(timestamp);
                    started = true;
                }
                clock.Observe(rendered, block, timestamp);
                input.Drain(block, rendered, clock);
                foreach (var message in input.Block.Messages)
                {
                    var placed = rendered + message.Offset;
                    var arrival = sent.Dequeue();
                    if (previousPlaced >= 0)
                    {
                        var expected = (arrival - previousSent) * rate / frequency;
                        maxSpacingError = Math.Max(maxSpacingError, (long)Math.Abs(placed - previousPlaced - expected));
                    }
                    previousPlaced = placed;
                    previousSent = arrival;
                    if (arrival - origin >= 3 * frequency)
                    {
                        // 届いてから、置いた位置が実際に鳴るまで (鳴り始めの遅れを含む)
                        var latency = placed - (arrival - origin - startDelay) * rate / frequency;
                        minLatency = Math.Min(minLatency, latency);
                        maxLatency = Math.Max(maxLatency, latency);
                        sumLatency += latency;
                        latencyCount++;
                    }
                }
                // このブロックの先頭のサンプルが実際に鳴る時刻 (デバイスの時計) と、出力の送信予定時刻との差。
                var actualPlay = origin + startDelay + rendered / deviceRate * frequency + (rendered >= stoppedFrom ? dipTicks : 0);
                playError = Math.Abs(clock.TimestampAt(rendered) - actualPlay) * 1000 / frequency;
                rendered += block;
            }
            // 最初のバッファを渡し終えたら、デバイスが鳴り始める
            if (n == 0 && rebase) clock.Rebase(origin + startDelay);
        }
        var late = diagnostics.Snapshot().Entries.Where(e => e.Kind == AudioDiagnosticKind.MidiLate).Sum(e => e.Count + e.StartupCount);        return ((int)late, clock, maxSpacingError, playError, minLatency, latencyCount > 0 ? sumLatency / latencyCount : 0, maxLatency);
    }

    [Theory]
    [InlineData(256, 480, 960)]  // WASAPI 共有型 (10 ms ごとにまとめて作る)
    [InlineData(256, 256, 256)]  // ASIO 型
    [InlineData(256, 960, 960)]  // WASAPI 排他型 (コールバックの間隔 = バッファの長さ)
    public void 低遅延では安定より平均の遅れが短く_最大も安定の遅れを超えず_遅延として数えない(int block, int period, int queue)
    {
        var stable = SimulateLatency(48000, block, period, queue, queue + block * 2, ppm: 0, seconds: 10, lowLatency: false);
        var low = SimulateLatency(48000, block, period, queue, queue + block * 2, ppm: 0, seconds: 10, lowLatency: true);
        Assert.Equal(0, low.Late);
        Assert.True(low.MeanLatency < stable.MeanLatency,
            $"低遅延の平均 {low.MeanLatency:F0}、安定の平均 {stable.MeanLatency:F0} フレーム");
        Assert.True(low.MaxLatency <= stable.Clock.DelayFrames + 1,
            $"低遅延の最大 {low.MaxLatency:F0}、安定の遅れ {stable.Clock.DelayFrames} フレーム");
        // 揺らぎは、コールバックの間隔 (+ まとめて作る端数の 1 ブロック) まで
        Assert.True(low.MaxLatency - low.MinLatency <= period + block,
            $"低遅延の揺らぎ {low.MaxLatency - low.MinLatency:F0} フレーム");
        // 表示の範囲は、実際の遅れを含む (時刻の丸めの分だけ余裕を見る)
        Assert.True(low.Clock.LowLatencyMinFrames <= low.Clock.LowLatencyMaxFrames);
        Assert.True(low.Clock.LowLatencyMinFrames <= low.MinLatency + 2, $"表示の最小 {low.Clock.LowLatencyMinFrames:F0}、実際 {low.MinLatency:F0}");
        Assert.True(low.Clock.LowLatencyMaxFrames >= low.MaxLatency - 2, $"表示の最大 {low.Clock.LowLatencyMaxFrames:F0}、実際 {low.MaxLatency:F0}");
    }

    [Fact]
    public void 低遅延では届いたものを次のブロックの先頭に届いた順で置き_SysExも通す()
    {
        long tick = Stopwatch.Frequency;
        var clock = new MidiRenderClock(48000, 512);
        clock.Start(tick);
        using var fake = new FakeInput();
        using var input = new MidiInputDevice(new(Tumiki.Core.Devices.MidiApi.WinMM, "fake", "fake"), fake, () => tick) { LowLatency = true };
        var diagnostics = new AudioDiagnostics();
        diagnostics.Start(TimeSpan.Zero);
        input.Diagnostics = diagnostics.Register(input, "MIDI入力", 48000);
        fake.Short(0xB0 | 7 << 8 | 100 << 16);
        fake.SysEx([0xF0, 0x7E, 0x7F, 0x09, 0x01, 0xF7]);
        tick += Stopwatch.Frequency / 1000;
        fake.Short(0x90 | 60 << 8 | 100 << 16);
        // 安定なら 512 フレーム後へ回すところを、すぐのブロックで出す
        input.Drain(512, 0, clock);
        var messages = input.Block.Messages.ToArray();
        Assert.Equal(3, messages.Length);
        Assert.Equal(0xB0, messages[0].Status);
        Assert.True(messages[1].IsSysEx);
        Assert.Equal(0x90, messages[2].Status);
        Assert.Equal([0xF0, 0x7E, 0x7F, 0x09, 0x01, 0xF7], input.Block.GetSysEx(messages[1]).ToArray());
        Assert.All(messages, m => Assert.Equal(0, m.Offset));
        // ずっと後のブロックで取り出しても、遅延としては数えない
        fake.Short(0x80 | 60 << 8);
        input.Drain(512, 48000, clock);
        Assert.Single(input.Block.Messages.ToArray());
        Assert.Equal(0, diagnostics.Snapshot().Count);
    }

    [Fact]
    public void 動作中に安定から低遅延へ切り替えると_待っていたイベントを順序を保ってすぐ出す()
    {
        long tick = Stopwatch.Frequency;
        var clock = new MidiRenderClock(48000, 4800);
        clock.Start(tick);
        using var fake = new FakeInput();
        using var input = new MidiInputDevice(new(Tumiki.Core.Devices.MidiApi.WinMM, "fake", "fake"), fake, () => tick);
        for (int note = 60; note < 64; note++)
        {
            fake.Short(0x90 | note << 8 | 100 << 16);
            tick += Stopwatch.Frequency / 1000;
        }
        input.Drain(512, 0, clock);
        Assert.Equal(0, input.Block.Count);
        input.LowLatency = true;
        input.Drain(512, 512, clock);
        Assert.Equal([60, 61, 62, 63], input.Block.Messages.ToArray().Select(m => (int)m.Data1));
        // 戻しても、取りこぼしや二重の取り出しはない
        input.LowLatency = false;
        fake.Short(0x80 | 60 << 8);
        input.Drain(512, 1024, clock);
        Assert.Equal(0, input.Block.Count);
        input.Drain(512, clock.SampleAt(tick), clock);
        Assert.Single(input.Block.Messages.ToArray());
    }

    [Fact]
    [Trait("Category", "Hardware")]
    public void DirectSoundの初期充填後は半分が再生されるまで読み進めない()
    {
        Assert.SkipUnless(Environment.GetEnvironmentVariable("TUMIKI_TEST_WASAPI_OUTPUT") == "1", "実機確認時のみ実行します");
        var source = new CountingSource();
        using var player = new DirectSoundOut(Guid.Empty, 200);
        player.Init(source);
        player.Play();
        Assert.True(SpinWait.SpinUntil(() => source.Reads.Count >= 2, 5000));
        player.Stop();
        var reads = source.Reads.ToArray();
        Assert.Equal(19200, reads[0].Frames); // 200 ms × 2
        Assert.Equal(9600, reads[1].Frames);
        Assert.True(Stopwatch.GetElapsedTime(reads[0].Tick, reads[1].Tick).TotalMilliseconds >= 100,
            "開始位置の通知だけで再充填すると、未再生の音声を上書きします");
    }

    sealed class CountingSource : IWaveProvider
    {
        public WaveFormat WaveFormat { get; } = WaveFormat.CreateIeeeFloatWaveFormat(48000, 2);
        public ConcurrentQueue<(long Tick, int Frames)> Reads { get; } = new();
        public int Read(Span<byte> buffer)
        {
            Reads.Enqueue((Stopwatch.GetTimestamp(), buffer.Length / WaveFormat.BlockAlign));
            buffer.Clear();
            return buffer.Length;
        }
    }

    sealed class FakeInput : IMidiInput
    {
        public event EventHandler<MidiInMessageEventArgs>? MessageReceived;
        public event EventHandler<MidiInSysexMessageEventArgs>? SysexMessageReceived;
        public void Start() { }
        public void Stop() { }
        public void Dispose() { }
        public void Short(int raw) => MessageReceived?.Invoke(this, new(raw, TimeSpan.Zero));
        public void SysEx(byte[] data) => SysexMessageReceived?.Invoke(this, new(data, TimeSpan.Zero));
    }
}
