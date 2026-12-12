// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using NAudio.Wave;
using Tumiki.Audio.Devices;
using Tumiki.Audio.Diagnostics;
using Tumiki.Audio.Engine;

namespace Tumiki.Tests;

public class LegacyBufferingTests
{
    [Theory]
    [InlineData(48000, 512, 500)]
    [InlineData(192000, 512, 500)]
    [InlineData(48000, 256, 20)]
    public void 大きな入力パケットとブロックの端数で欠落を繰り返さない(int rate, int block, int latency)
    {
        var context = new DeviceOpenContext(rate, block, latency);
        var diagnostics = new AudioDiagnostics();
        diagnostics.Start(TimeSpan.Zero);
        var input = new InputBus(1, block, context.RingFrames)
        {
            MaxLatencyFrames = context.MaxLatencyFrames,
            PrerollFrames = context.LatencyFrames + block,
        };
        input.Ring.Diagnostics = diagnostics.Register(input, "入力", rate);
        input.Ring.ReportUnderflow = true;
        var master = new OutputBus(1, block, context.RingFrames);
        var secondary = new OutputBus(1, block, context.RingFrames);
        master.Ring.Diagnostics = diagnostics.Register(master, "マスター出力", rate);
        secondary.Ring.Diagnostics = diagnostics.Register(secondary, "追加出力", rate);
        var engine = new AudioEngine();
        engine.SetHook(new TransferHook(input, master, secondary));
        var format = WaveFormat.CreateIeeeFloatWaveFormat(rate, 1);
        var masterProvider = new BusWaveProvider(master, format, frames =>
        {
            while (master.Ring.AvailableFrames < frames) engine.ProcessBlock(block, rate);
        }, 0);
        var secondaryProvider = new BusWaveProvider(secondary, format, null, context.MaxLatencyFrames);
        var packet = Enumerable.Repeat(0.25f, context.LatencyFrames).ToArray();
        var output = new byte[packet.Length * sizeof(float)];

        // WinMMは開始時に3バッファを続けて要求する。追加出力には、このまとまった生成量も収まる必要がある。
        for (int i = 0; i < 3; i++) masterProvider.Read(output);
        for (int i = 0; i < 3; i++) secondaryProvider.Read(output);
        for (int i = 0; i < 64; i++)
        {
            Assert.Equal(packet.Length, input.Ring.Write(packet));
            masterProvider.Read(output);
            secondaryProvider.Read(output);
            if (i >= 3)
                for (int sample = 0; sample < packet.Length; sample++) Assert.Equal(0.25f, BitConverter.ToSingle(output, sample * sizeof(float)));
        }
        Assert.Equal(0, diagnostics.Snapshot().Count);
    }

    [Fact]
    public void 充填待機はデータを消費せず_実際の不足後は再充填する()
    {
        var diagnostics = new AudioDiagnostics();
        diagnostics.Start(TimeSpan.Zero);
        var input = new InputBus(1, 4, 24) { PrerollFrames = 8 };
        input.Ring.ReportUnderflow = true;
        input.Ring.Diagnostics = diagnostics.Register(input, "入力", 48000);
        input.Ring.Write([1, 2, 3, 4]);
        Array.Fill(input.Block[0], -1f);
        Assert.False(input.Pull(4));
        Assert.Equal(4, input.Ring.AvailableFrames);
        Assert.All(input.Block[0], value => Assert.Equal(0, value));
        Assert.Equal(0, diagnostics.Snapshot().Count);
        input.Ring.Write([5, 6, 7, 8]);
        Assert.True(input.Pull(4));
        Assert.Equal([1f, 2f, 3f, 4f], input.Block[0]);
        Assert.True(input.Pull(4));
        input.Ring.Write([9, 10]);
        Assert.False(input.Pull(4));
        Assert.Equal(1, diagnostics.Snapshot().Count);
        Assert.Equal(2, Assert.Single(diagnostics.Snapshot().Entries).Frames);
        input.Ring.Write([11, 12, 13, 14]);
        Assert.False(input.Pull(4));
        Assert.Equal(4, input.Ring.AvailableFrames);
        Assert.Equal(1, diagnostics.Snapshot().Count);
        input.Ring.Write([15, 16, 17, 18]);
        Assert.True(input.Pull(4));
        Assert.Equal([11f, 12f, 13f, 14f], input.Block[0]);
    }

    sealed class TransferHook(InputBus input, OutputBus master, OutputBus secondary) : IBlockHook
    {
        public void BeginBlock(int frames, long startTimestamp)
        {
            input.Pull(frames);
            master.BeginBlock(frames);
            secondary.BeginBlock(frames);
        }

        public void EndBlock(int frames)
        {
            input.Block[0].AsSpan(0, frames).CopyTo(master.Block[0]);
            input.Block[0].AsSpan(0, frames).CopyTo(secondary.Block[0]);
            master.Commit(frames);
            secondary.Commit(frames);
        }
    }
}
