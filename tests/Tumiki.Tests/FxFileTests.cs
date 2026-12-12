// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using Tumiki.Vst2;

namespace Tumiki.Tests;

public class FxFileTests
{
    [Fact]
    public void パラメータ方式のプログラムは往復で同じになる()
    {
        var program = new FxProgram(0x12345678, 3, "テスト", [0f, 0.25f, 1f], null);

        var bytes = FxFile.WriteProgram(program);
        var back = FxFile.ReadProgram(bytes);

        Assert.False(FxFile.IsBank(bytes));
        Assert.Equal(program.FxId, back.FxId);
        Assert.Equal(program.FxVersion, back.FxVersion);
        Assert.Equal([0f, 0.25f, 1f], back.Params!);
        Assert.Null(back.Chunk);
        // 名前は ASCII だけを書くので、日本語は '?' になる (プリセットの名前は 27 文字までの ASCII という決まり)
        Assert.Equal("???", back.Name);
    }

    [Fact]
    public void チャンク方式のプログラムは往復で同じになる()
    {
        byte[] chunk = [1, 2, 3, 4, 5, 250, 251];
        var bytes = FxFile.WriteProgram(new FxProgram(42, 1, "Lead", null, chunk));

        var back = FxFile.ReadProgram(bytes);

        Assert.Equal(chunk, back.Chunk);
        Assert.Null(back.Params);
        Assert.Equal("Lead", back.Name);
    }

    [Fact]
    public void バンクは往復で同じになる()
    {
        var chunkBank = FxFile.WriteBank(new FxBank(7, 2, 5, null, [9, 8, 7]));
        var chunkBack = FxFile.ReadBank(chunkBank);
        Assert.True(FxFile.IsBank(chunkBank));
        Assert.Equal([9, 8, 7], chunkBack.Chunk);
        Assert.Equal(5, chunkBack.CurrentProgram);

        var paramBank = FxFile.WriteBank(new FxBank(7, 2, 1, [new(7, 2, "A", [0.1f, 0.2f], null), new(7, 2, "B", [0.3f, 0.4f], null)], null));
        var paramBack = FxFile.ReadBank(paramBank);
        Assert.Equal(2, paramBack.Programs!.Count);
        Assert.Equal([0.3f, 0.4f], paramBack.Programs[1].Params!);
        Assert.Equal("B", paramBack.Programs[1].Name);
        Assert.Equal(1, paramBack.CurrentProgram);
    }

    [Fact]
    public void ファイルの先頭は_ビッグエンディアンのCcnKと全体の長さ()
    {
        var bytes = FxFile.WriteProgram(new FxProgram(1, 1, "x", [0.5f], null));

        Assert.Equal("CcnK", System.Text.Encoding.ASCII.GetString(bytes, 0, 4));
        Assert.Equal("FxCk", System.Text.Encoding.ASCII.GetString(bytes, 8, 4));
        var length = (bytes[4] << 24) | (bytes[5] << 16) | (bytes[6] << 8) | bytes[7];
        Assert.Equal(bytes.Length - 8, length);
    }

    [Fact]
    public void 壊れたファイルは例外にする()
    {
        Assert.Throws<InvalidDataException>(() => FxFile.ReadProgram([1, 2, 3]));
        Assert.Throws<InvalidDataException>(() => FxFile.ReadProgram(new byte[64]));
        var good = FxFile.WriteProgram(new FxProgram(1, 1, "x", [0.5f, 0.5f], null));
        Assert.Throws<InvalidDataException>(() => FxFile.ReadProgram(good.AsSpan(0, good.Length - 4)));
        // プログラムのファイルをバンクとして読むことはできない
        Assert.Throws<InvalidDataException>(() => FxFile.ReadBank(good));
    }
}
