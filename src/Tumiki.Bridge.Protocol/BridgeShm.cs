// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.IO.MemoryMappedFiles;
using System.Runtime.InteropServices;

namespace Tumiki.Bridge;

/// <summary>共有メモリと名前つきイベントの名前。セッション ID から決める。</summary>
public static class BridgeNames
{
    public static string Pipe(string id) => $"TumikiBridge_{id}";
    public static string Shm(string id) => $@"Local\TumikiBridge_{id}_shm";
    public static string Request(string id) => $@"Local\TumikiBridge_{id}_req";
    public static string Response(string id) => $@"Local\TumikiBridge_{id}_resp";
}

/// <summary>
/// 共有メモリの中の MIDI メッセージ 1 件 (8 バイト)。SysEx (Status = 0xF0) は、本体を、別の SysEx の領域に置き、
/// その領域の中の位置を Data1 (下位) と Data2 (上位) に入れる。
/// </summary>
[StructLayout(LayoutKind.Sequential, Size = 8)]
public struct BridgeMidi
{
    public int Offset;
    public byte Status;
    public byte Data1;
    public byte Data2;

    /// <summary>MIDI 入力のポートの番号 (複数のポートを持つ音源用)。0 が最初のポート。出力では使わない。</summary>
    public byte Port;

    public static BridgeMidi ForSysEx(int offset, int poolPosition, int port = 0) =>
        new() { Offset = offset, Status = 0xF0, Data1 = (byte)poolPosition, Data2 = (byte)(poolPosition >> 8), Port = (byte)port };

    /// <summary>SysEx の本体の、SysEx の領域の中の位置。</summary>
    public readonly int SysExPosition => Data1 | (Data2 << 8);
}

/// <summary>SysEx の領域 (1 ブロック分) の書き込みと読み出し。1 件は、[長さ 2 バイト][本体] の形で、続けて置く。</summary>
public static class BridgeSysEx
{
    /// <summary>pool の used の位置に data を置く。入らなければ -1。入ったら、その位置を返す。</summary>
    public static int TryWrite(Span<byte> pool, ref int used, ReadOnlySpan<byte> data)
    {
        if (data.Length == 0 || data.Length > ushort.MaxValue || used + 2 + data.Length > pool.Length || used > ushort.MaxValue) return -1;
        var position = used;
        pool[position] = (byte)data.Length;
        pool[position + 1] = (byte)(data.Length >> 8);
        data.CopyTo(pool[(position + 2)..]);
        used += 2 + data.Length;
        return position;
    }

    /// <summary>position に置かれた SysEx の本体。範囲がおかしければ空。</summary>
    public static ReadOnlySpan<byte> Read(ReadOnlySpan<byte> pool, int position)
    {
        if (position < 0 || position + 2 > pool.Length) return default;
        var length = pool[position] | (pool[position + 1] << 8);
        return position + 2 + length > pool.Length ? default : pool.Slice(position + 2, length);
    }
}

/// <summary>
/// 音と MIDI の受け渡し用の共有メモリ。作るのはブリッジ側 (ノードを作ってポートの数がわかってから)、開くのは本体側。
/// 配置: [ヘッダー 80 バイト][MIDI 入力 1024 件][MIDI 出力 1024 件][SysEx 入力 32 KB][SysEx 出力 32 KB][オーディオ入力: チャンネルごとに capacity サンプル][オーディオ出力: 同]。
/// 1 ブロックの流れ: 本体が入力と RequestSeq を書いて Request を鳴らす → ブリッジが処理して、出力と ResponseSeq を書いて Response を鳴らす。
/// 本体が待ちきれなかったブロックの遅れた応答を、次のブロックの応答と取り違えないよう、通し番号 (RequestSeq / ResponseSeq) で照合する。
/// </summary>
public sealed unsafe class BridgeShm : IDisposable
{
    public const int HeaderSize = 80;
    public const int MaxMidi = 1024;

    /// <summary>SysEx の本体を入れる領域の大きさ (入力用と出力用それぞれ。1 ブロック分)。</summary>
    public const int SysExPoolBytes = 32 * 1024;

    // ヘッダー内の位置 (int)
    const int OffRequestSeq = 0;
    const int OffResponseSeq = 4;
    const int OffFrames = 8;
    const int OffMidiInCount = 12;
    const int OffMidiOutCount = 16;
    const int OffLatency = 20;
    const int OffStatus = 24;

    readonly MemoryMappedFile _file;
    readonly MemoryMappedViewAccessor _view;
    readonly byte* _base;
    readonly bool _ownsFile;

    public BridgeShm(string name, int inputChannels, int outputChannels, int capacity, bool create)
    {
        InputChannels = inputChannels;
        OutputChannels = outputChannels;
        Capacity = capacity;
        Size = HeaderSize + 2 * MaxMidi * sizeof(BridgeMidi) + 2L * SysExPoolBytes + (long)(inputChannels + outputChannels) * capacity * sizeof(float);

        _ownsFile = create;
        _file = create ? MemoryMappedFile.CreateNew(name, Size) : MemoryMappedFile.OpenExisting(name);
        _view = _file.CreateViewAccessor(0, Size);
        byte* pointer = null;
        _view.SafeMemoryMappedViewHandle.AcquirePointer(ref pointer);
        _base = pointer + _view.PointerOffset;
        if (create) new Span<byte>(_base, (int)Math.Min(Size, int.MaxValue)).Clear();
    }

    public int InputChannels { get; }

    public int OutputChannels { get; }

    /// <summary>1 ブロックで受け渡せる最大のサンプル数。</summary>
    public int Capacity { get; }

    public long Size { get; }

    int* Header(int offset) => (int*)(_base + offset);

    public int RequestSeq { get => Volatile.Read(ref *Header(OffRequestSeq)); set => Volatile.Write(ref *Header(OffRequestSeq), value); }

    public int ResponseSeq { get => Volatile.Read(ref *Header(OffResponseSeq)); set => Volatile.Write(ref *Header(OffResponseSeq), value); }

    public int Frames { get => *Header(OffFrames); set => *Header(OffFrames) = value; }

    public int MidiInCount { get => *Header(OffMidiInCount); set => *Header(OffMidiInCount) = value; }

    public int MidiOutCount { get => *Header(OffMidiOutCount); set => *Header(OffMidiOutCount) = value; }

    /// <summary>ブリッジ側のノードが今申告している遅延 (サンプル)。ブロックごとに更新される。</summary>
    public int Latency { get => Volatile.Read(ref *Header(OffLatency)); set => Volatile.Write(ref *Header(OffLatency), value); }

    /// <summary>0 = 処理できた、1 = ノードが例外を出した。</summary>
    public int Status { get => Volatile.Read(ref *Header(OffStatus)); set => Volatile.Write(ref *Header(OffStatus), value); }

    // 時間情報 (本体が書き、ブリッジが読む)。ヘッダーの 32 バイト目から: テンポ (double)、位置のサンプル数 (long)、位置の 4 分音符 (double)、
    // 再生中か (int)、拍子の分子 (int)、分母 (int)
    const int OffTempo = 32;
    const int OffPositionSamples = 40;
    const int OffPositionPpq = 48;
    const int OffPlaying = 56;
    const int OffNumerator = 60;
    const int OffDenominator = 64;

    /// <summary>ブロックの先頭の、テンポと再生の状態を書く (本体側)。</summary>
    public void WriteTransport(double tempo, long positionSamples, double positionPpq, bool playing, int numerator, int denominator)
    {
        *(double*)(_base + OffTempo) = tempo;
        *(long*)(_base + OffPositionSamples) = positionSamples;
        *(double*)(_base + OffPositionPpq) = positionPpq;
        *Header(OffPlaying) = playing ? 1 : 0;
        *Header(OffNumerator) = numerator;
        *Header(OffDenominator) = denominator;
    }

    /// <summary>本体が書いた、テンポと再生の状態を読む (ブリッジ側)。</summary>
    public (double Tempo, long PositionSamples, double PositionPpq, bool Playing, int Numerator, int Denominator) ReadTransport() => (
        *(double*)(_base + OffTempo), *(long*)(_base + OffPositionSamples), *(double*)(_base + OffPositionPpq),
        *Header(OffPlaying) != 0, *Header(OffNumerator), *Header(OffDenominator));

    public Span<BridgeMidi> MidiIn => new(_base + HeaderSize, MaxMidi);

    public Span<BridgeMidi> MidiOut => new(_base + HeaderSize + MaxMidi * sizeof(BridgeMidi), MaxMidi);

    /// <summary>本体からブリッジへ送る SysEx の本体 (MidiIn の SysEx が参照する)。</summary>
    public Span<byte> SysExIn => new(_base + HeaderSize + 2 * MaxMidi * sizeof(BridgeMidi), SysExPoolBytes);

    /// <summary>ブリッジから本体へ返す SysEx の本体 (MidiOut の SysEx が参照する)。</summary>
    public Span<byte> SysExOut => new(_base + HeaderSize + 2 * MaxMidi * sizeof(BridgeMidi) + SysExPoolBytes, SysExPoolBytes);

    long AudioBase => HeaderSize + 2L * MaxMidi * sizeof(BridgeMidi) + 2L * SysExPoolBytes;

    public Span<float> Input(int channel)
    {
        if ((uint)channel >= (uint)InputChannels) throw new ArgumentOutOfRangeException(nameof(channel));
        return new Span<float>(_base + AudioBase + (long)channel * Capacity * sizeof(float), Capacity);
    }

    public Span<float> Output(int channel)
    {
        if ((uint)channel >= (uint)OutputChannels) throw new ArgumentOutOfRangeException(nameof(channel));
        return new Span<float>(_base + AudioBase + (long)(InputChannels + channel) * Capacity * sizeof(float), Capacity);
    }

    public void Dispose()
    {
        _view.SafeMemoryMappedViewHandle.ReleasePointer();
        _view.Dispose();
        _file.Dispose();
    }
}
