// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using Tumiki.Audio.Engine;
using Tumiki.Audio.Session;

namespace Tumiki.Tests;

public class MidiClockTests
{
    const int Rate = 48000;
    const int Block = 256;

    [Fact]
    public void 位置を移すと_次のブロックの先頭で反映される()
    {
        var transport = new Transport { Tempo = 120 };
        transport.Advance(Block, Rate);
        transport.Locate(8);
        Assert.Equal(0, transport.PositionPpq); // まだ反映しない

        var state = transport.Begin();
        Assert.Equal(8, state.PositionPpq);
        Assert.Equal(8 * 60 / 120.0 * Rate, state.PositionSamples); // 4 秒分

        transport.Rewind();
        Assert.Equal(0, transport.Begin().PositionPpq);
    }

    /// <summary>トランスポートを動かしながら、送出に 1 ブロックずつ渡す。before でブロックごとに操作できる。送ったもの (通算の位置, 状態, データ) を返す。</summary>
    static List<(long Position, byte Status, byte Data1, byte Data2)> Send(Transport transport, int blocks, Action<Transport, int>? before = null,
        bool songPosition = true, bool whenStopped = false)
    {
        var output = new MidiBuffer();
        var sender = new MidiClockSender([output], songPosition, whenStopped, Rate);
        var sent = new List<(long, byte, byte, byte)>();
        for (int b = 0; b < blocks; b++)
        {
            before?.Invoke(transport, b);
            output.Clear();
            sender.BeforeTransport(Block, transport);
            var state = transport.Begin();
            transport.Advance(Block, Rate);
            sender.AfterBlock(Block, state);
            foreach (var m in output.Messages) sent.Add(((long)b * Block + m.Offset, m.Status, m.Data1, m.Data2));
        }
        return sent;
    }

    [Fact]
    public void 再生の頭で開始を送り_そのあとクロックを1000サンプルごとに送る_止めると停止()
    {
        var transport = new Transport { Tempo = 120 };
        // 120 BPM・48 kHz: 4 分音符 = 24000 サンプル、クロックは 1000 サンプルごと
        var sent = Send(transport, 400, (t, b) =>
        {
            if (b == 0) t.IsPlaying = true;
            if (b == 300) t.IsPlaying = false;
        });

        Assert.Equal((0L, (byte)0xFA, (byte)0, (byte)0), sent[0]);
        Assert.Equal(0xF8, sent[1].Status);
        Assert.Equal(0, sent[1].Position);
        var clocks = sent.Where(m => m.Status == 0xF8).Select(m => m.Position).ToList();
        var stopAt = 300L * Block;
        Assert.Equal(Enumerable.Range(0, (int)(stopAt / 1000) + (stopAt % 1000 == 0 ? 0 : 1)).Select(i => i * 1000L), clocks);
        var stop = Assert.Single(sent, m => m.Status == 0xFC);
        Assert.Equal(stopAt, stop.Position);
    }

    [Fact]
    public void 途中の位置から再生すると_ソングポジションと続きを送る()
    {
        var transport = new Transport { Tempo = 120 };
        transport.Locate(2.5); // 16 分音符で 10 個目
        var sent = Send(transport, 3, (t, b) =>
        {
            if (b == 1) t.IsPlaying = true;
        });

        // 止まっている間に位置が変わったので、まずソングポジション。再生を始めるときにもう一度 → 続き
        var start = sent.SkipWhile(m => m.Position < Block).ToList();
        Assert.Equal((byte)0xF2, start[0].Status);
        Assert.Equal((byte)10, start[0].Data1);
        Assert.Equal((byte)0, start[0].Data2);
        Assert.Equal((byte)0xFB, start[1].Status);
        Assert.DoesNotContain(sent, m => m.Status == 0xFA);
        // 2.5 拍はクロックの刻み (1/24) の倍数なので、続きの直後にクロック
        Assert.Equal((byte)0xF8, start[2].Status);
        Assert.Equal(Block, start[2].Position);
    }

    [Fact]
    public void 停止中も送る設定なら_止まっていてもクロックを送る()
    {
        var sent = Send(new Transport { Tempo = 120 }, 100, whenStopped: true);
        Assert.Equal(Enumerable.Range(0, 26).Select(i => i * 1000L), sent.Where(m => m.Status == 0xF8).Select(m => m.Position));
        Assert.DoesNotContain(sent, m => m.Status is 0xFA or 0xFC);
    }

    /// <summary>外部のクロック (と開始・停止など) を、ブロックごとに追従へ渡す。events は (通算の位置, 状態, データ1, データ2)。</summary>
    static (Transport Transport, MidiClockFollower Follower) Follow(IEnumerable<(long Position, byte Status, byte Data1, byte Data2)> events, long totalFrames,
        Action<Transport, long>? afterBlock = null)
    {
        var transport = new Transport { Tempo = 120 };
        var input = new MidiBuffer();
        var follower = new MidiClockFollower(input, followStartStop: true, Rate);
        var queue = new Queue<(long Position, byte Status, byte Data1, byte Data2)>(events.OrderBy(e => e.Position));
        for (long start = 0; start < totalFrames; start += Block)
        {
            input.Clear();
            while (queue.Count > 0 && queue.Peek().Position < start + Block)
            {
                var e = queue.Dequeue();
                input.Add(new MidiMessage((int)(e.Position - start), e.Status, e.Data1, e.Data2));
            }
            follower.BeforeTransport(Block, transport);
            transport.Begin();
            transport.Advance(Block, Rate);
            afterBlock?.Invoke(transport, start);
        }
        return (transport, follower);
    }

    static IEnumerable<(long, byte, byte, byte)> Clocks(double bpm, long from, int count, int jitter = 0)
    {
        var interval = 60.0 * Rate / bpm / 24;
        var random = new Random(1);
        for (int i = 0; i < count; i++)
            yield return ((long)Math.Round(from + i * interval) + random.Next(-jitter, jitter + 1), (byte)0xF8, (byte)0, (byte)0);
    }

    [Fact]
    public void クロックの間隔からテンポを求める_少し揺れていても合う()
    {
        // 125 BPM: 間隔 960 サンプル。±48 サンプル (±1 ms。MIDI の受信時刻の揺れくらい) 揺らしても、ふらつかない
        var tempos = new List<double>();
        var (transport, follower) = Follow(Clocks(125, 0, 200, jitter: 48), 200 * 960, (t, _) => tempos.Add(t.Tempo));
        Assert.InRange(transport.Tempo, 124.9, 125.1);
        Assert.All(tempos.Skip(tempos.Count / 2), t => Assert.InRange(t, 124.9, 125.1));
        Assert.True(follower.IsReceiving);
    }

    [Fact]
    public void 間隔の外れ値では_テンポが跳ねない()
    {
        var clocks = Clocks(125, 0, 100).ToList();
        clocks.RemoveAt(60); // 1 つ取りこぼす (間隔が 2 倍)
        clocks.Add((clocks[30].Item1 + 10, 0xF8, 0, 0)); // 余計なものが 1 つ紛れる (間隔が短い)
        var tempos = new List<double>();
        Follow(clocks, 100 * 960, (t, _) => tempos.Add(t.Tempo));
        Assert.All(tempos.Skip(20), t => Assert.InRange(t, 120.0, 130.0));
    }

    [Fact]
    public void 開始で頭から再生し_停止で止まり_ソングポジションで位置が移る()
    {
        var events = new List<(long, byte, byte, byte)>
        {
            (1000, 0xFA, 0, 0),
        };
        events.AddRange(Clocks(120, 1000, 48)); // 2 拍分
        events.Add((1000 + 48 * 1000, 0xFC, 0, 0));
        events.Add((60000, 0xF2, 32, 0)); // 16 分音符 32 個 = 8 拍
        var playing = new List<bool>();
        var (transport, _) = Follow(events, 70000, (t, _) => playing.Add(t.IsPlaying));

        Assert.Contains(true, playing);
        Assert.False(transport.IsPlaying);
        Assert.Equal(8, transport.Begin().PositionPpq);
    }

    [Fact]
    public void 再生中に位置がずれると_クロックの数えた位置に合わせ直す()
    {
        var events = new List<(long, byte, byte, byte)> { (0, 0xFA, 0, 0) };
        events.AddRange(Clocks(120, 0, 24 * 8)); // 8 拍
        var moved = false;
        var (transport, _) = Follow(events, 24 * 8 * 1000, (t, start) =>
        {
            // 途中で、誰かが位置を大きく動かした
            if (!moved && start >= 48000)
            {
                t.Locate(20);
                moved = true;
            }
        });
        // 8 拍のクロックのあとなので、位置はおよそ 8 拍に戻っている
        Assert.InRange(transport.PositionPpq, 7.8, 8.2);
    }

    [Fact]
    public void 送出したクロックを追従させると_テンポと再生がそろう()
    {
        var source = new Transport { Tempo = 98.5 };
        var sent = Send(source, 800, (t, b) =>
        {
            if (b == 10) t.IsPlaying = true;
            if (b == 700) t.IsPlaying = false;
        });

        var states = new List<bool>();
        var (follower, _) = Follow(sent, 800L * Block, (t, _) => states.Add(t.IsPlaying));
        Assert.InRange(follower.Tempo, 98.4, 98.6);
        Assert.Contains(true, states);
        Assert.False(follower.IsPlaying);
    }
}
