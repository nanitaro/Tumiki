// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using Tumiki.Audio.Devices;

namespace Tumiki.Tests;

public sealed class SysExAssemblerTests
{
    [Fact]
    public void 分割されたSysExは_F7が来るまで保持し_先頭のF0が省略されても補う()
    {
        var assembler = new SysExAssembler(16);
        Assert.Equal(SysExAssemblyResult.Incomplete, assembler.Append([0x7E, 0x7F], out _));
        Assert.Equal(SysExAssemblyResult.Incomplete, assembler.Append([], out _));
        Assert.Equal(SysExAssemblyResult.Complete, assembler.Append([0x09, 0x01, 0xF7], out var message));
        Assert.Equal(new byte[] { 0xF0, 0x7E, 0x7F, 0x09, 0x01, 0xF7 }, message.ToArray());
    }

    [Fact]
    public void 新しいF0は_未完了のメッセージを捨て_最初のF7までを返す()
    {
        var assembler = new SysExAssembler(16);
        Assert.Equal(SysExAssemblyResult.Incomplete, assembler.Append([0xF0, 1, 2], out _));
        Assert.Equal(SysExAssemblyResult.Complete, assembler.Append([0xF0, 3, 0xF7, 4, 5], out var message));
        Assert.Equal(new byte[] { 0xF0, 3, 0xF7 }, message.ToArray());
        Assert.Equal(SysExAssemblyResult.Complete, assembler.Append([6, 0xF7], out message));
        Assert.Equal(new byte[] { 0xF0, 6, 0xF7 }, message.ToArray());
    }

    [Fact]
    public void バッファの上限ちょうどなら完成し_あふれた後も次のメッセージを受け取れる()
    {
        var assembler = new SysExAssembler(4);
        Assert.Equal(SysExAssemblyResult.Complete, assembler.Append([0xF0, 1, 2, 0xF7], out var message));
        Assert.Equal(4, message.Length);
        Assert.Equal(SysExAssemblyResult.Incomplete, assembler.Append([0xF0, 1, 2], out _));
        Assert.Equal(SysExAssemblyResult.Overflow, assembler.Append([3, 0xF7], out message));
        Assert.True(message.IsEmpty);
        Assert.Equal(SysExAssemblyResult.Complete, assembler.Append([0xF0, 0xF7], out message));
        Assert.Equal(new byte[] { 0xF0, 0xF7 }, message.ToArray());
    }
}
