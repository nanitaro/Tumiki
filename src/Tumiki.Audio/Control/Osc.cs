// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Buffers.Binary;
using System.Text;

namespace Tumiki.Audio.Control;

/// <summary>OSC のメッセージ 1 つ (アドレスと、引数の並び)。引数は int / float / double / long / string / bool / byte[] / null (nil)。</summary>
public sealed record OscMessage(string Address, IReadOnlyList<object?> Args)
{
    /// <summary>
    /// index 番の引数を数値として読む (int / float / double / long / bool)。なければ null。
    /// NaN と ±∞ も null にする (そのまま通すと、テンポやゲインが NaN になって、プロジェクトを保存できなくなるため)。
    /// </summary>
    public double? Number(int index) => RawNumber(index) is { } v && double.IsFinite(v) ? v : null;

    /// <summary>index 番の引数が、数ではあるが NaN か ±∞ か (引数がないのとは区別して、メッセージごと捨てるため)。</summary>
    public bool IsNonFinite(int index) => RawNumber(index) is { } v && !double.IsFinite(v);

    double? RawNumber(int index)
    {
        if (index >= Args.Count) return null;
        return Args[index] switch
        {
            int i => i,
            float f => f,
            double d => d,
            long l => l,
            bool b => b ? 1 : 0,
            _ => null,
        };
    }
}

/// <summary>
/// OSC 1.0 の受信側のパーサ (自前。メッセージとバンドル、型タグ i f s b h d t T F N I)。外のライブラリは使わない。
/// 壊れたパケットは、例外にせず捨てる (読めたところまでのメッセージだけ返す)。
/// </summary>
public static class OscParser
{
    /// <summary>入れ子にできるバンドルの深さの上限 (壊れたパケットで、深く潜らないように)。</summary>
    const int MaxDepth = 8;

    /// <summary>1 パケットから取り出すメッセージの数の上限。小さなメッセージをバンドルに詰めた大量送信で、解析と確保が膨らまないようにする。超えた分は読まずに捨てる。</summary>
    public const int MaxMessagesPerPacket = 256;

    public static IReadOnlyList<OscMessage> Parse(ReadOnlySpan<byte> packet)
    {
        var result = new List<OscMessage>();
        try
        {
            ParseInto(packet, result, 0);
        }
        catch (Exception ex) when (ex is FormatException or ArgumentOutOfRangeException or IndexOutOfRangeException)
        {
            // 壊れていた。読めた分だけ返す
        }
        return result;
    }

    static void ParseInto(ReadOnlySpan<byte> data, List<OscMessage> result, int depth)
    {
        if (data.Length == 0 || depth > MaxDepth || result.Count >= MaxMessagesPerPacket) return;
        if (data[0] == '#')
        {
            // バンドル: "#bundle\0" + 時刻 (8 バイト) + (大きさ int32 + 中身) の繰り返し
            if (data.Length < 16 || !data[..8].SequenceEqual("#bundle\0"u8)) throw new FormatException("バンドルの先頭が違います");
            var pos = 16;
            while (pos + 4 <= data.Length && result.Count < MaxMessagesPerPacket)
            {
                var size = BinaryPrimitives.ReadInt32BigEndian(data[pos..]);
                pos += 4;
                if (size < 0 || pos + size > data.Length) throw new FormatException("バンドルの要素の大きさが合いません");
                ParseInto(data.Slice(pos, size), result, depth + 1);
                pos += size;
            }
            return;
        }
        result.Add(ParseMessage(data));
    }

    static OscMessage ParseMessage(ReadOnlySpan<byte> data)
    {
        var pos = 0;
        var address = ReadString(data, ref pos);
        if (address.Length == 0 || address[0] != '/') throw new FormatException("アドレスが '/' で始まっていません");
        var args = new List<object?>();
        if (pos >= data.Length) return new OscMessage(address, args); // 型タグのない古い形式: 引数なし

        var tags = ReadString(data, ref pos);
        if (tags.Length == 0 || tags[0] != ',') return new OscMessage(address, args); // 型タグがない: 引数は読まない
        foreach (var tag in tags.AsSpan(1))
        {
            switch (tag)
            {
                case 'i': args.Add(BinaryPrimitives.ReadInt32BigEndian(Take(data, ref pos, 4))); break;
                case 'f': args.Add(BinaryPrimitives.ReadSingleBigEndian(Take(data, ref pos, 4))); break;
                case 'h': args.Add(BinaryPrimitives.ReadInt64BigEndian(Take(data, ref pos, 8))); break;
                case 'd': args.Add(BinaryPrimitives.ReadDoubleBigEndian(Take(data, ref pos, 8))); break;
                case 't': Take(data, ref pos, 8); args.Add(null); break; // 時刻は使わない
                case 's': args.Add(ReadString(data, ref pos)); break;
                case 'b':
                    var size = BinaryPrimitives.ReadInt32BigEndian(Take(data, ref pos, 4));
                    if (size < 0) throw new FormatException("ブロブの大きさが負です");
                    args.Add(Take(data, ref pos, size).ToArray());
                    pos = Align(pos);
                    break;
                case 'T': args.Add(true); break;
                case 'F': args.Add(false); break;
                case 'N': args.Add(null); break;
                case 'I': args.Add(null); break; // インパルス (引数なしの合図)
                default: throw new FormatException($"知らない型タグです: {tag}");
            }
        }
        return new OscMessage(address, args);
    }

    /// <summary>pos から n バイトを取って進める。足りなければ FormatException。</summary>
    static ReadOnlySpan<byte> Take(ReadOnlySpan<byte> data, ref int pos, int n)
    {
        if (n < 0 || pos + n > data.Length) throw new FormatException("データが足りません");
        var slice = data.Slice(pos, n);
        pos += n;
        return slice;
    }

    /// <summary>null で終わる文字列 (UTF-8) を読み、4 バイトの境界まで進める。</summary>
    static string ReadString(ReadOnlySpan<byte> data, ref int pos)
    {
        var end = data[pos..].IndexOf((byte)0);
        if (end < 0) throw new FormatException("文字列が終わっていません");
        var text = Encoding.UTF8.GetString(data.Slice(pos, end));
        pos = Align(pos + end + 1);
        if (pos > data.Length) throw new FormatException("文字列の詰め物が足りません");
        return text;
    }

    static int Align(int pos) => (pos + 3) & ~3;
}
