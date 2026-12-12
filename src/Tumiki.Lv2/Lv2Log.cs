// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Tumiki.Lv2;

public enum Lv2LogLevel
{
    Note,
    Warning,
    Error,
}

/// <summary>
/// log 拡張の printf / vprintf。C# は可変長引数の関数を公開できないので、printf は、決まった数のスロット (ポインターの幅) を受ける関数として公開する。
/// Windows の cdecl では、可変長引数は (x64 の 4 番目までの実数も) 同じスロットの並びに入るので、そのまま va_list の形になる。
/// 渡された数より多く受けても、呼び出し元のスタックを読むだけだが、書式が求める数が受けた数より多いときは、整形しない。
/// </summary>
internal static unsafe partial class Lv2Log
{
    const int Slots = 16;

    /// <summary>書式が使うスロットの数。分からない書式 (%n など) は -1。</summary>
    internal static int CountSlots(ReadOnlySpan<byte> format, bool is64Bit)
    {
        var slots = 0;
        for (int i = 0; i < format.Length; i++)
        {
            if (format[i] != '%') continue;
            if (++i >= format.Length) return -1;
            if (format[i] == '%') continue;
            var wide = false;
            for (; i < format.Length; i++)
            {
                var c = (char)format[i];
                if (c == '*') slots++;
                else if (c is 'l' && i + 1 < format.Length && format[i + 1] == 'l') { wide = true; i++; }
                else if (c is 'I' && i + 2 < format.Length && format[i + 1] == '6' && format[i + 2] == '4') { wide = true; i += 2; }
                else if (c is 'j') wide = true;
                else if (c is 'L') return -1;
                else if (!(char.IsAsciiDigit(c) || c is '-' or '+' or ' ' or '#' or '.' or 'h' or 'l' or 'z' or 't')) break;
            }
            if (i >= format.Length) return -1;
            switch ((char)format[i])
            {
                case 'd' or 'i' or 'u' or 'x' or 'X' or 'o' or 'c':
                    slots += wide && !is64Bit ? 2 : 1;
                    break;
                case 'f' or 'F' or 'e' or 'E' or 'g' or 'G' or 'a' or 'A':
                    slots += is64Bit ? 1 : 2;
                    break;
                case 's' or 'p':
                    slots++;
                    break;
                default:
                    return -1;
            }
        }
        return slots;
    }

    static int Write(void* handle, uint type, byte* format, nint* arguments, int available)
    {
        // オーディオスレッドでは、文字列を作らない (メモリを確保するため)
        if (handle == null || format == null || Lv2Plugin.IsAudioThread) return 0;
        if (GCHandle.FromIntPtr((nint)handle).Target is not Lv2Plugin plugin || plugin.Log is not { } log) return 0;
        var slots = CountSlots(MemoryMarshal.CreateReadOnlySpanFromNullTerminated(format), Environment.Is64BitProcess);
        string text;
        if (slots >= 0 && slots <= available)
        {
            const int capacity = 2048;
            var buffer = stackalloc byte[capacity];
            buffer[0] = 0;
            // 2 = 収まらないときも 0 で終える (C99 の snprintf と同じ)
            VSPrintf(2, buffer, capacity, format, 0, arguments);
            buffer[capacity - 1] = 0;
            text = NativeText.Read(buffer);
        }
        else text = NativeText.Read(format);
        text = text.Trim();
        if (text.Length > 0) log(type == Urids.LogError ? Lv2LogLevel.Error : type == Urids.LogWarning ? Lv2LogLevel.Warning : Lv2LogLevel.Note, text);
        return text.Length;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    public static int VPrintf(void* handle, uint type, byte* format, nint* arguments)
    {
        try { return Write(handle, type, format, arguments, int.MaxValue); } catch { return 0; }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    public static int Printf(void* handle, uint type, byte* format, nint a0, nint a1, nint a2, nint a3, nint a4, nint a5, nint a6, nint a7,
        nint a8, nint a9, nint a10, nint a11, nint a12, nint a13, nint a14, nint a15)
    {
        try
        {
            var arguments = stackalloc nint[Slots] { a0, a1, a2, a3, a4, a5, a6, a7, a8, a9, a10, a11, a12, a13, a14, a15 };
            return Write(handle, type, format, arguments, Slots);
        }
        catch
        {
            return 0;
        }
    }

    [LibraryImport("ucrtbase.dll", EntryPoint = "__stdio_common_vsprintf")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int VSPrintf(ulong options, byte* buffer, nuint count, byte* format, nint locale, nint* arguments);
}
