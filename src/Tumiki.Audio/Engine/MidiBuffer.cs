// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

namespace Tumiki.Audio.Engine;

/// <summary>
/// ブロック内の MIDI メッセージ 1 件。ふつうのメッセージは Status / Data1 / Data2 の 3 バイト。
/// SysEx (Status = 0xF0) は、本体を持てないので、持ち主の MidiBuffer の SysEx の表の番号 (Link) だけを持つ。
/// 本体は MidiBuffer.GetSysEx で取り出す (別のバッファへ移すときは MidiBuffer.AddFrom で、本体ごと写す)。
/// </summary>
public readonly record struct MidiMessage(int Offset, byte Status, byte Data1, byte Data2, int Link = 0)
{
    public const byte SysExStatus = 0xF0;

    public int Channel => Status & 0x0F;

    public int Command => Status & 0xF0;

    public bool IsChannelMessage => Status is >= 0x80 and < 0xF0;

    /// <summary>SysEx か (本体は、持ち主の MidiBuffer.GetSysEx で取り出す)。</summary>
    public bool IsSysEx => Status == SysExStatus;

    /// <summary>WinMM の短いメッセージ形式 (status | data1 &lt;&lt; 8 | data2 &lt;&lt; 16)。SysEx には使えない。</summary>
    public int Raw => Status | (Data1 << 8) | (Data2 << 16);

    public static MidiMessage FromRaw(int offset, int raw) => new(offset, (byte)raw, (byte)(raw >> 8), (byte)(raw >> 16));
}

/// <summary>
/// 1 ブロック分の MIDI メッセージ。容量はあらかじめ確保し、オーディオスレッドではメモリを確保しない。
/// SysEx は、本体 (F0 から F7 まで) を、固定の大きさのバイト領域に入れる。収まらないものは捨てて、Dropped を増やす。
/// </summary>
public sealed class MidiBuffer
{
    public const int DefaultCapacity = 1024;

    /// <summary>SysEx の本体を入れる領域の大きさ (バイト)。GS / XG の設定は 100 バイト前後、大きくても数百バイト。</summary>
    public const int DefaultSysExBytes = 8192;

    /// <summary>1 ブロックに入れられる SysEx の数。</summary>
    public const int MaxSysExMessages = 64;

    readonly MidiMessage[] _messages;
    readonly byte[] _sysExBytes;
    readonly (int Start, int Length)[] _sysEx = new (int, int)[MaxSysExMessages];
    int _sysExCount;
    int _sysExUsed;

    public MidiBuffer(int capacity = DefaultCapacity, int sysExBytes = DefaultSysExBytes)
    {
        _messages = new MidiMessage[capacity];
        _sysExBytes = new byte[sysExBytes];
    }

    public int Count { get; private set; }

    public int Capacity => _messages.Length;

    /// <summary>容量を超えて捨てたメッセージの数 (診断用)。</summary>
    public int Dropped { get; private set; }

    public ReadOnlySpan<MidiMessage> Messages => _messages.AsSpan(0, Count);

    public void Clear()
    {
        Count = 0;
        Dropped = 0;
        _sysExCount = 0;
        _sysExUsed = 0;
    }

    /// <summary>ふつうのメッセージを足す。SysEx は、本体を持てないので、AddSysEx か AddFrom で足す (ここでは足さない)。</summary>
    public bool Add(in MidiMessage message)
    {
        if (message.IsSysEx)
        {
            Dropped++;
            return false;
        }
        if (Count >= _messages.Length)
        {
            Dropped++;
            return false;
        }
        _messages[Count++] = message;
        return true;
    }

    /// <summary>SysEx を足す。data は F0 から F7 までのすべて。</summary>
    public bool AddSysEx(int offset, ReadOnlySpan<byte> data)
    {
        if (data.Length == 0 || Count >= _messages.Length || _sysExCount >= _sysEx.Length || _sysExUsed + data.Length > _sysExBytes.Length)
        {
            Dropped++;
            return false;
        }
        data.CopyTo(_sysExBytes.AsSpan(_sysExUsed));
        _sysEx[_sysExCount] = (_sysExUsed, data.Length);
        _messages[Count++] = new MidiMessage(offset, MidiMessage.SysExStatus, 0, 0, _sysExCount);
        _sysExUsed += data.Length;
        _sysExCount++;
        return true;
    }

    /// <summary>SysEx の本体 (F0 から F7 まで)。SysEx でない、または、表にないときは空。</summary>
    public ReadOnlySpan<byte> GetSysEx(in MidiMessage message)
    {
        if (!message.IsSysEx || (uint)message.Link >= (uint)_sysExCount) return default;
        var (start, length) = _sysEx[message.Link];
        return _sysExBytes.AsSpan(start, length);
    }

    /// <summary>別のバッファのメッセージを足す。SysEx なら、本体も写す。</summary>
    public bool AddFrom(MidiBuffer source, in MidiMessage message) =>
        message.IsSysEx ? AddSysEx(message.Offset, source.GetSysEx(message)) : Add(message);

    /// <summary>オフセットを変えて足す (サブブロックに分けて処理するときなど)。</summary>
    public bool AddFrom(MidiBuffer source, in MidiMessage message, int offset) =>
        message.IsSysEx ? AddSysEx(offset, source.GetSysEx(message)) : Add(message with { Offset = offset });

    public void AddRange(MidiBuffer source)
    {
        foreach (ref readonly var m in source.Messages) AddFrom(source, m);
    }

    /// <summary>オフセット順に並べ替える。同じオフセットの順序は保つ (挿入ソート、メモリ確保なし)。</summary>
    public void SortByOffset()
    {
        var span = _messages.AsSpan(0, Count);
        for (int i = 1; i < span.Length; i++)
        {
            var item = span[i];
            int j = i - 1;
            while (j >= 0 && span[j].Offset > item.Offset)
            {
                span[j + 1] = span[j];
                j--;
            }
            span[j + 1] = item;
        }
    }
}
