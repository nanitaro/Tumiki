// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

namespace Tumiki.Audio.Devices;

internal enum SysExAssemblyResult { Incomplete, Complete, Overflow }

/// <summary>分割された SysEx を固定バッファにまとめる。呼び出し側で、入力の書き手どうしを排他する。</summary>
internal sealed class SysExAssembler(int capacity)
{
    readonly byte[] _buffer = new byte[capacity];
    int _length;

    /// <summary>完成したメッセージは、次の Append までに消費する。末尾の F7 より後ろは残さない。</summary>
    public SysExAssemblyResult Append(ReadOnlySpan<byte> fragment, out ReadOnlySpan<byte> message)
    {
        message = default;
        if (fragment.IsEmpty) return SysExAssemblyResult.Incomplete;
        // F0 は新しいメッセージの始まり。途中のメッセージを残さない。
        if (fragment[0] == 0xF0) _length = 0;
        else if (_length == 0) _buffer[_length++] = 0xF0;

        if (_length + fragment.Length > _buffer.Length)
        {
            _length = 0;
            return SysExAssemblyResult.Overflow;
        }
        fragment.CopyTo(_buffer.AsSpan(_length));
        _length += fragment.Length;
        var end = Array.IndexOf(_buffer, (byte)0xF7, 0, _length);
        if (end < 0) return SysExAssemblyResult.Incomplete;
        message = _buffer.AsSpan(0, end + 1);
        _length = 0;
        return SysExAssemblyResult.Complete;
    }
}
