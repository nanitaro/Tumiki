// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Collections.Concurrent;
using System.Diagnostics;
using NAudio.Midi;
using Tumiki.Audio.Devices;
using Tumiki.Audio.Diagnostics;
using MidiMessage = Tumiki.Audio.Engine.MidiMessage;
using Tumiki.Core.Devices;

namespace Tumiki.Tests;

[Collection("Plugins")]
public sealed class MidiOutputTimingTests
{
    sealed class VirtualClock : IMidiSendClock
    {
        long _now = Stopwatch.Frequency * 10;
        readonly AutoResetEvent _advanced = new(false);
        public long Timestamp => Volatile.Read(ref _now);
        public void Advance(long value) { Volatile.Write(ref _now, value); _advanced.Set(); }
        public void WaitUntil(long timestamp, WaitHandle interrupt)
        {
            if (Timestamp < timestamp) WaitHandle.WaitAny([interrupt, _advanced]);
        }
        public void Dispose() => _advanced.Dispose();
    }

    sealed class Output(Func<long> timestamp) : IMidiOutput
    {
        public ConcurrentQueue<(long Time, int Raw, string SysEx)> Sent { get; } = new();
        public void Send(int message) => Sent.Enqueue((timestamp(), message, ""));
        public void SendBuffer(byte[] bytes) => Sent.Enqueue((timestamp(), 0, Convert.ToHexString(bytes)));
        public void Dispose() { }
    }

    static MidiOutputDevice Device(Output output, IMidiSendClock clock) => new(new(MidiApi.WinMM, "fake", "test"), output, clock);
    static void WaitFor(Func<bool> predicate) => Assert.True(SpinWait.SpinUntil(predicate, 5000));

    [Theory]
    [InlineData(48000, 512)]
    [InlineData(48000, 2048)]
    [InlineData(96000, 2048)]
    public void 先読みした複数ブロックでも960PPQの予約を早送りせずに送信する(int rate, int block)
    {
        var clock = new VirtualClock();
        long origin = clock.Timestamp;
        var render = new MidiRenderClock(rate, rate * 2);
        render.Start(origin);
        var output = new Output(() => clock.Timestamp);
        using var device = Device(output, clock);
        // BPM120・960PPQの25/50サンプル刻み。全イベントを先に予約する。
        int step = rate / 1920;
        int first = block - step;
        long[] positions = Enumerable.Range(0, 100).Select(i => (long)first + i * step).ToArray();
        foreach (long start in Enumerable.Range(0, (int)(positions[^1] / block) + 1).Select(i => (long)i * block))
        {
            foreach (var position in positions.Where(p => p >= start && p < start + block))
                device.Block.Add(new MidiMessage((int)(position - start), 0xB0, 1, (byte)Array.IndexOf(positions, position)));
            device.Flush(start, render);
        }
        device.Start();
        Assert.Empty(output.Sent);
        for (int i = 0; i < positions.Length; i++)
        {
            long due = render.TimestampAt(positions[i]);
            clock.Advance(due - 1);
            Assert.Equal(i, output.Sent.Count);
            clock.Advance(due);
            int count = i + 1;
            WaitFor(() => output.Sent.Count == count);
        }
        Assert.Equal(positions.Select(render.TimestampAt), output.Sent.Select(m => m.Time));
        Assert.Equal(Enumerable.Range(0, 100), output.Sent.Select(m => m.Raw >> 16));
    }

    [Fact]
    public void 同時刻のCCとSysExとノートの順序を保ち_停止時は未来の予約を送らず音を止める()
    {
        var clock = new VirtualClock();
        long origin = clock.Timestamp;
        var render = new MidiRenderClock(48000, 0);
        render.Start(origin);
        var output = new Output(() => clock.Timestamp);
        using var device = Device(output, clock);
        device.Block.Add(new MidiMessage(480, 0xB2, 0, 1));
        device.Block.AddSysEx(480, [0xF0, 0x7E, 0xF7]);
        device.Block.Add(new MidiMessage(480, 0x92, 60, 100));
        device.Block.Add(new MidiMessage(48000, 0x92, 70, 100));
        device.Flush(0, render);
        device.Start();
        clock.Advance(render.TimestampAt(480));
        WaitFor(() => output.Sent.Count == 3);
        var timer = Stopwatch.StartNew();
        device.Dispose();
        Assert.True(timer.ElapsedMilliseconds < 1000);
        var sent = output.Sent.ToArray();
        Assert.Equal(6, sent.Length);
        Assert.Equal(0xB2 | 1 << 16, sent[0].Raw);
        Assert.Equal("F07EF7", sent[1].SysEx);
        Assert.Equal(0x92 | 60 << 8 | 100 << 16, sent[2].Raw);
        Assert.Equal(0xB2 | 64 << 8, sent[3].Raw);
        Assert.Equal(0xB2 | 120 << 8, sent[4].Raw);
        Assert.Equal(0xB2 | 123 << 8, sent[5].Raw);
    }

    [Fact]
    public void 期限を過ぎた出力は待たずに送り_遅れを出力側の診断に記録する()
    {
        var clock = new VirtualClock();
        var render = new MidiRenderClock(48000, 0);
        render.Start(clock.Timestamp);
        var output = new Output(() => clock.Timestamp);
        using var device = Device(output, clock);
        var diagnostics = new AudioDiagnostics();
        diagnostics.Start(TimeSpan.Zero);
        device.Diagnostics = diagnostics.Register(device, "MIDI出力テスト", 48000);
        device.Block.Add(new MidiMessage(0, 0xB0, 7, 100));
        device.Flush(0, render);
        clock.Advance(render.TimestampAt(480));
        device.Start();
        WaitFor(() => output.Sent.Count == 1);
        var entry = Assert.Single(diagnostics.Snapshot().Entries);
        Assert.Equal(AudioDiagnosticKind.MidiLate, entry.Kind);
        Assert.Equal(480, entry.MaxFrames);
    }

    [Fact]
    public void 予約キュー満杯でSysEx領域を消費し続けず_解放後も送信できる()
    {
        var clock = new VirtualClock();
        var render = new MidiRenderClock(48000, 0);
        render.Start(clock.Timestamp);
        var output = new Output(() => clock.Timestamp);
        using var device = Device(output, clock);
        for (int block = 0; block < 4; block++)
        {
            for (int i = 0; i < 1024; i++) device.Block.Add(new MidiMessage(0, 0xB0, 1, 0));
            device.Flush(0, render);
        }
        for (int i = 0; i < 2000; i++)
        {
            device.Block.AddSysEx(0, new byte[256]);
            device.Flush(0, render);
        }
        Assert.Equal(2000, device.Overflows);
        device.Start();
        WaitFor(() => output.Sent.Count == 4096);
        device.Block.AddSysEx(1, [0xF0, 0x7E, 0xF7]);
        device.Flush(0, render);
        clock.Advance(render.TimestampAt(1));
        WaitFor(() => output.Sent.Count == 4097);
        Assert.Equal("F07EF7", output.Sent.Last().SysEx);
    }

    [Fact]
    public void 実時間で遠い予定時刻を待っていても停止ですぐ中断する()
    {
        var output = new Output(Stopwatch.GetTimestamp);
        using var device = new MidiOutputDevice(new(MidiApi.WinMM, "fake", "test"), output);
        var render = new MidiRenderClock(48000, 0);
        render.Start(Stopwatch.GetTimestamp());
        device.Block.Add(new MidiMessage(480000, 0x90, 60, 100));
        device.Flush(0, render);
        device.Start();
        var timer = Stopwatch.StartNew();
        device.Stop();
        Assert.True(timer.ElapsedMilliseconds < 1000);
        Assert.Empty(output.Sent);
    }

    [Fact]
    public void 実時間の待機でもブロック内の異なる予定時刻まで送信を待つ()
    {
        var output = new Output(Stopwatch.GetTimestamp);
        using var device = new MidiOutputDevice(new(MidiApi.WinMM, "fake", "test"), output);
        var render = new MidiRenderClock(48000, 0);
        render.Start(Stopwatch.GetTimestamp() + Stopwatch.Frequency / 10);
        foreach (int offset in new[] { 0, 2400, 4800 })
            device.Block.Add(new MidiMessage(offset, 0xB0, 1, 0));
        device.Flush(0, render);
        device.Start();
        WaitFor(() => output.Sent.Count == 3);
        var actual = output.Sent.ToArray();
        for (int i = 0; i < 3; i++) Assert.True(actual[i].Time >= render.TimestampAt(i * 2400));
        Assert.True(actual[2].Time - actual[0].Time >= Stopwatch.Frequency / 20);
    }
}
