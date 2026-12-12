// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using Tumiki.Vst2;
using Tumiki.Vst2.Interop;

namespace Tumiki.Tests;

public unsafe class Vst2BufferTests
{
    [Fact]
    public void 音声領域はチャンネルごとに分かれ再確保で初期化される()
    {
        using var buffers = new Vst2AudioBuffers();
        buffers.Allocate(3, 2, 32);
        Assert.True(buffers.Inputs[1] == buffers.Inputs[0] + 32);
        Assert.True(buffers.Outputs[0] == buffers.Inputs[0] + 96);
        Assert.True(buffers.Outputs[1] == buffers.Outputs[0] + 32);
        buffers.Input(0).Fill(1);
        buffers.Output(0).Fill(2);
        Assert.All(buffers.Input(1).ToArray(), value => Assert.Equal(0, value));
        Assert.All(buffers.Output(1).ToArray(), value => Assert.Equal(0, value));

        buffers.Allocate(1, 1, 64);
        Assert.Equal(64, buffers.Input(0).Length);
        Assert.True(buffers.Outputs[0] == buffers.Inputs[0] + 64);
        Assert.All(buffers.Input(0).ToArray(), value => Assert.Equal(0, value));
        Assert.All(buffers.Output(0).ToArray(), value => Assert.Equal(0, value));
        buffers.Dispose();
        buffers.Dispose();
        Assert.True(buffers.Inputs == null && buffers.Outputs == null);
    }

    [Fact]
    public void 入出力ゼロでもポインターの表を用意できる()
    {
        using var buffers = new Vst2AudioBuffers();
        buffers.Allocate(0, 0, 64);
        Assert.True(buffers.Inputs != null && buffers.Outputs != null);
        Assert.True(buffers.Inputs[0] == null && buffers.Outputs[0] == null);
    }

    [Fact]
    public void 短いMIDIとSysExの順序と本体を保持し次のブロックで再利用できる()
    {
        using var buffers = new Vst2EventBuffers();
        byte[] bytes = [0xF0, 0x41, 0xF7];
        Assert.True(buffers.EnqueueMidi(1, 0x90, 60, 100));
        Assert.True(buffers.EnqueueSysEx(2, bytes));
        Assert.True(buffers.EnqueueMidi(3, 0x80, 60, 0));
        bytes[1] = 0;
        var events = buffers.Prepare();
        Assert.Equal(3, events->Count);
        var snapshot = buffers.PendingEvents();
        Assert.Equal(new[] { VstEventType.Midi, VstEventType.MidiSysEx, VstEventType.Midi }, snapshot.Select(e => e.Type));
        Assert.Equal(new[] { 1, 2, 3 }, snapshot.Select(e => e.Offset));
        Assert.Equal(new byte[] { 0xF0, 0x41, 0xF7 }, snapshot[1].Data);

        buffers.Clear();
        Assert.Equal(0, buffers.PendingEventCount);
        Assert.True(buffers.EnqueueSysEx(0, [0xF0, 0x42, 0xF7]));
        Assert.Equal(1, buffers.Prepare()->Count);
        Assert.Equal(new byte[] { 0xF0, 0x42, 0xF7 }, Assert.Single(buffers.PendingEvents()).Data);
        buffers.Dispose();
        buffers.Dispose();
    }

    [Fact]
    public void イベント数とSysEx数と本体容量の上限を守る()
    {
        using var buffers = new Vst2EventBuffers();
        for (int i = 0; i < 1024; i++) Assert.True(buffers.EnqueueMidi(0, 0x90, 60, 100));
        Assert.False(buffers.EnqueueMidi(0, 0x90, 60, 100));
        Assert.False(buffers.EnqueueSysEx(0, [0xF0, 0xF7]));
        Assert.Equal(1024, buffers.Prepare()->Count);
        buffers.Clear();

        for (int i = 0; i < 64; i++) Assert.True(buffers.EnqueueSysEx(0, [0xF0, 0xF7]));
        Assert.False(buffers.EnqueueSysEx(0, [0xF0, 0xF7]));
        Assert.True(buffers.EnqueueMidi(0, 0x90, 60, 100));
        Assert.Equal(65, buffers.PendingEventCount);
        buffers.Clear();

        Assert.False(buffers.EnqueueSysEx(0, []));
        Assert.False(buffers.EnqueueSysEx(0, new byte[65537]));
        Assert.Equal(0, buffers.PendingEventCount);
        Assert.True(buffers.EnqueueSysEx(0, new byte[65536]));
        Assert.False(buffers.EnqueueSysEx(0, [0xF0, 0xF7]));
        Assert.Equal(1, buffers.PendingEventCount);
        buffers.Clear();
        Assert.True(buffers.EnqueueSysEx(0, [0xF0, 0xF7]));
    }

    [Fact]
    public void 準備後のバッファ操作はマネージドメモリを確保しない()
    {
        using var audio = new Vst2AudioBuffers();
        using var events = new Vst2EventBuffers();
        audio.Allocate(1, 1, 64);
        ReadOnlySpan<byte> sysEx = [0xF0, 0x41, 0xF7];
        for (int i = 0; i < 128; i++)
        {
            events.EnqueueMidi(0, 0x90, 60, 100);
            events.EnqueueSysEx(0, sysEx);
            events.Prepare();
            events.Clear();
            audio.Input(0).Fill(1);
            audio.Output(0).Clear();
        }
        var before = GC.GetAllocatedBytesForCurrentThread();
        bool accepted = true;
        for (int i = 0; i < 128; i++)
        {
            accepted &= events.EnqueueMidi(0, 0x90, 60, 100);
            accepted &= events.EnqueueSysEx(0, sysEx);
            events.Prepare();
            events.Clear();
            audio.Input(0).Fill(1);
            audio.Output(0).Clear();
        }
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.True(accepted);
        Assert.Equal(0, allocated);
    }
}
