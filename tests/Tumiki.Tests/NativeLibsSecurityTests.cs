// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;
using NAudio.SoundFile;

namespace Tumiki.Tests;

/// <summary>
/// 同梱の libsndfile に、Tumiki で当てたセキュリティの修正 (build\native\ports\libsndfile) が入っているかを見張る。
/// ファイルは、テストの出力先の下の、このテスト専用のフォルダに作って、終わったら消す。
/// </summary>
public sealed class NativeLibsSecurityTests : IDisposable
{
    readonly string _folder;

    public NativeLibsSecurityTests()
    {
        _folder = Path.Combine(AppContext.BaseDirectory, "NativeLibsSecurityTests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_folder);
    }

    public void Dispose()
    {
        if (Directory.Exists(_folder) && Path.GetFullPath(_folder).StartsWith(AppContext.BaseDirectory, StringComparison.OrdinalIgnoreCase))
            Directory.Delete(_folder, recursive: true);
    }

    /// <summary>
    /// CVE-2026-37555: IMA ADPCM の WAV で、1 ブロックのサンプル数 × ブロック数が int をあふれると、
    /// 修正前はフレーム数を int で計算して、負の値や小さすぎる値になった。
    /// あふれるには 2 GB を超えるデータが要るので、データの部分はスパース (ディスクを使わない 0 の並び) にする。
    /// 100 ブロックは、あふれない大きさで、見出しの作りが正しいことを確かめる。
    /// </summary>
    [Theory]
    [InlineData(100L)]
    [InlineData(32800L)]
    public void ImaAdpcmFrameCountDoesNotOverflow(long blocks)
    {
        const int channels = 2;
        const int blockAlign = 65535;
        const int samplesPerBlock = (blockAlign - 4 * channels) * 2 / channels + 1;  // libsndfile が求める値 (65528)
        long dataBytes = blocks * blockAlign;

        var path = Path.Combine(_folder, $"ima-{blocks}.wav");
        using (var stream = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite))
        {
            Assert.SkipUnless(TryMakeSparse(stream.SafeFileHandle), "スパースファイルを作れない (NTFS 以外)");
            var header = ImaWavHeader(channels, 44100, blockAlign, samplesPerBlock, dataBytes);
            stream.Write(header);
            stream.SetLength(header.Length + dataBytes);
        }

        using var reader = new SoundFileReader(path);
        Assert.Equal(samplesPerBlock * blocks, reader.Length / reader.WaveFormat.BlockAlign);
    }

    /// <summary>RIFF / fmt (IMA ADPCM) / data の見出しだけを作る。data の中身は呼び出し側で足す。</summary>
    static byte[] ImaWavHeader(int channels, int sampleRate, int blockAlign, int samplesPerBlock, long dataBytes)
    {
        using var ms = new MemoryStream();
        using var w = new BinaryWriter(ms, Encoding.ASCII);
        const int fmtSize = 20;
        w.Write("RIFF"u8);
        w.Write((uint)(4 + (8 + fmtSize) + 8 + dataBytes));
        w.Write("WAVE"u8);
        w.Write("fmt "u8);
        w.Write(fmtSize);
        w.Write((ushort)0x11);  // WAVE_FORMAT_IMA_ADPCM
        w.Write((ushort)channels);
        w.Write(sampleRate);
        w.Write((int)((long)sampleRate * blockAlign / samplesPerBlock));
        w.Write((ushort)blockAlign);
        w.Write((ushort)4);  // bits per sample
        w.Write((ushort)2);  // 拡張の大きさ
        w.Write((ushort)samplesPerBlock);
        w.Write("data"u8);
        w.Write((uint)dataBytes);
        w.Flush();
        return ms.ToArray();
    }

    const uint FsctlSetSparse = 0x000900C4;

    static bool TryMakeSparse(SafeFileHandle handle) =>
        DeviceIoControl(handle, FsctlSetSparse, IntPtr.Zero, 0, IntPtr.Zero, 0, out _, IntPtr.Zero);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool DeviceIoControl(SafeFileHandle device, uint ioControlCode, IntPtr inBuffer, uint inBufferSize,
        IntPtr outBuffer, uint outBufferSize, out uint bytesReturned, IntPtr overlapped);
}
