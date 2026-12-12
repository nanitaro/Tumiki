// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Buffers.Binary;
using System.Text;

namespace Tumiki.Vst2;

/// <summary>.fxp の中身 (プログラム 1 つ)。Params か Chunk のどちらかを持つ。</summary>
public sealed record FxProgram(int FxId, int FxVersion, string Name, float[]? Params, byte[]? Chunk);

/// <summary>.fxb の中身 (バンク)。Programs か Chunk のどちらかを持つ。</summary>
public sealed record FxBank(int FxId, int FxVersion, int CurrentProgram, IReadOnlyList<FxProgram>? Programs, byte[]? Chunk);

/// <summary>
/// VST2 のプリセットファイル (.fxp / .fxb)。数値はすべてビッグエンディアン。
/// 'CcnK' + 全体の長さ + 種類 ('FxCk' パラメータのプログラム / 'FPCh' チャンクのプログラム /
/// 'FxBk' パラメータのバンク / 'FBCh' チャンクのバンク)。
/// </summary>
public static class FxFile
{
    const int Magic = 0x43636E4B; // 'CcnK'

    static int Cc(string s) => (s[0] << 24) | (s[1] << 16) | (s[2] << 8) | s[3];

    static readonly int s_params = Cc("FxCk");
    static readonly int s_programChunk = Cc("FPCh");
    static readonly int s_bankParams = Cc("FxBk");
    static readonly int s_bankChunk = Cc("FBCh");

    // ---- 書き出し ----

    public static byte[] WriteProgram(FxProgram program)
    {
        var body = new MemoryStream();
        var w = new BigEndianWriter(body);
        WriteProgramBody(w, program);
        return Wrap(body);
    }

    public static byte[] WriteBank(FxBank bank)
    {
        var body = new MemoryStream();
        var w = new BigEndianWriter(body);
        var chunked = bank.Chunk != null;
        w.Int(chunked ? s_bankChunk : s_bankParams);
        w.Int(2);
        w.Int(bank.FxId);
        w.Int(bank.FxVersion);
        w.Int(chunked ? 0 : bank.Programs?.Count ?? 0);
        w.Int(bank.CurrentProgram);
        w.Bytes(new byte[124]);
        if (chunked)
        {
            w.Int(bank.Chunk!.Length);
            w.Bytes(bank.Chunk);
        }
        else
        {
            foreach (var p in bank.Programs ?? [])
            {
                var program = new MemoryStream();
                WriteProgramBody(new BigEndianWriter(program), p);
                w.Int(Magic);
                w.Int((int)program.Length);
                w.Bytes(program.ToArray());
            }
        }
        return Wrap(body);
    }

    static void WriteProgramBody(BigEndianWriter w, FxProgram program)
    {
        var chunked = program.Chunk != null;
        w.Int(chunked ? s_programChunk : s_params);
        w.Int(1);
        w.Int(program.FxId);
        w.Int(program.FxVersion);
        w.Int(chunked ? 1 : program.Params?.Length ?? 0);
        w.Bytes(Encoding.ASCII.GetBytes(program.Name.PadRight(28, '\0')[..27] + "\0"));
        if (chunked)
        {
            w.Int(program.Chunk!.Length);
            w.Bytes(program.Chunk);
        }
        else
        {
            foreach (var value in program.Params ?? []) w.Float(value);
        }
    }

    static byte[] Wrap(MemoryStream body)
    {
        var result = new byte[8 + body.Length];
        BinaryPrimitives.WriteInt32BigEndian(result, Magic);
        BinaryPrimitives.WriteInt32BigEndian(result.AsSpan(4), (int)body.Length);
        body.ToArray().CopyTo(result, 8);
        return result;
    }

    // ---- 読み込み ----

    /// <summary>ファイルの種類。.fxp なら Program、.fxb なら Bank。</summary>
    public static bool IsBank(ReadOnlySpan<byte> data)
    {
        var kind = ReadKind(data);
        return kind == s_bankParams || kind == s_bankChunk;
    }

    static int ReadKind(ReadOnlySpan<byte> data)
    {
        if (data.Length < 12 || BinaryPrimitives.ReadInt32BigEndian(data) != Magic) throw new InvalidDataException("プリセットファイルではありません (CcnK がありません)");
        return BinaryPrimitives.ReadInt32BigEndian(data.Slice(8));
    }

    public static FxProgram ReadProgram(ReadOnlySpan<byte> data)
    {
        var kind = ReadKind(data);
        if (kind != s_params && kind != s_programChunk) throw new InvalidDataException("プログラムのファイル (.fxp) ではありません");
        return ReadProgramBody(data.Slice(8));
    }

    static FxProgram ReadProgramBody(ReadOnlySpan<byte> d)
    {
        var r = new BigEndianReader(d);
        var kind = r.Int();
        r.Int(); // 版
        var id = r.Int();
        var version = r.Int();
        var count = r.Int();
        var name = Encoding.ASCII.GetString(r.Bytes(28)).TrimEnd('\0');
        if (kind == s_programChunk) return new FxProgram(id, version, name, null, r.Bytes(r.Int()).ToArray());
        if (count < 0 || count > 1_000_000) throw new InvalidDataException("パラメータの数が不正です");
        var values = new float[count];
        for (int i = 0; i < count; i++) values[i] = r.Float();
        return new FxProgram(id, version, name, values, null);
    }

    public static FxBank ReadBank(ReadOnlySpan<byte> data)
    {
        var kind = ReadKind(data);
        if (kind != s_bankParams && kind != s_bankChunk) throw new InvalidDataException("バンクのファイル (.fxb) ではありません");
        var r = new BigEndianReader(data.Slice(8));
        r.Int();
        var version = r.Int();
        var id = r.Int();
        var fxVersion = r.Int();
        var count = r.Int();
        var current = version >= 2 ? r.Int() : 0;
        r.Bytes(version >= 2 ? 124 : 128);
        if (kind == s_bankChunk) return new FxBank(id, fxVersion, current, null, r.Bytes(r.Int()).ToArray());
        if (count < 0 || count > 100_000) throw new InvalidDataException("プログラムの数が不正です");
        var programs = new List<FxProgram>(count);
        for (int i = 0; i < count; i++)
        {
            r.Int(); // CcnK
            var length = r.Int();
            programs.Add(ReadProgramBody(r.Bytes(length)));
        }
        return new FxBank(id, fxVersion, current, programs, null);
    }

    // ---- ビッグエンディアンの読み書き ----

    sealed class BigEndianWriter(Stream stream)
    {
        readonly byte[] _buffer = new byte[4];

        public void Int(int value)
        {
            BinaryPrimitives.WriteInt32BigEndian(_buffer, value);
            stream.Write(_buffer);
        }

        public void Float(float value)
        {
            BinaryPrimitives.WriteSingleBigEndian(_buffer, value);
            stream.Write(_buffer);
        }

        public void Bytes(byte[] bytes) => stream.Write(bytes);
    }

    ref struct BigEndianReader(ReadOnlySpan<byte> data)
    {
        readonly ReadOnlySpan<byte> _data = data;
        int _position;

        public int Int()
        {
            var v = BinaryPrimitives.ReadInt32BigEndian(Take(4));
            return v;
        }

        public float Float() => BinaryPrimitives.ReadSingleBigEndian(Take(4));

        public ReadOnlySpan<byte> Bytes(int count) => Take(count);

        ReadOnlySpan<byte> Take(int count)
        {
            if (count < 0 || _position + count > _data.Length) throw new InvalidDataException("プリセットファイルが途中で切れています");
            var span = _data.Slice(_position, count);
            _position += count;
            return span;
        }
    }
}
