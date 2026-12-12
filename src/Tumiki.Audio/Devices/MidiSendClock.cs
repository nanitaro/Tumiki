// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Tumiki.Audio.Devices;

internal interface IMidiSendClock : IDisposable
{
    long Timestamp { get; }
    void WaitUntil(long timestamp, WaitHandle interrupt);
}

/// <summary>送信スレッド専用の高分解能待機。停止・新規予約で中断できる。</summary>
internal sealed class MidiSendClock : IMidiSendClock
{
    sealed class TimerHandle : WaitHandle
    {
        public TimerHandle()
        {
            // CREATE_WAITABLE_TIMER_HIGH_RESOLUTION / SYNCHRONIZE | TIMER_MODIFY_STATE
            SafeWaitHandle = CreateWaitableTimerExW(IntPtr.Zero, null, 2, 0x00100002);
            if (SafeWaitHandle.IsInvalid) throw new Win32Exception(Marshal.GetLastWin32Error());
        }
    }

    readonly TimerHandle _timer = new();
    readonly WaitHandle[] _waits = new WaitHandle[2];
    public long Timestamp => Stopwatch.GetTimestamp();

    public void WaitUntil(long timestamp, WaitHandle interrupt)
    {
        long remaining = timestamp - Timestamp;
        if (remaining <= 0) return;
        // 最後の約0.5 msのみ短くスピンし、長い待機はカーネルに任せる。
        // 960PPQ/BPM120の約0.52 ms間隔を、タイマーの起床遅延で潰さないための余裕。
        long spinTicks = Math.Max(1, Stopwatch.Frequency / 2000);
        if (remaining <= spinTicks)
        {
            Thread.SpinWait(32);
            return;
        }
        long due = -Math.Max(1, (long)((remaining - spinTicks) * (double)TimeSpan.TicksPerSecond / Stopwatch.Frequency));
        if (!SetWaitableTimer(_timer.SafeWaitHandle, ref due, 0, IntPtr.Zero, IntPtr.Zero, false))
            throw new Win32Exception(Marshal.GetLastWin32Error());
        _waits[0] = interrupt;
        _waits[1] = _timer;
        WaitHandle.WaitAny(_waits);
    }

    public void Dispose() => _timer.Dispose();

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
    static extern SafeWaitHandle CreateWaitableTimerExW(IntPtr attributes, string? name, uint flags, uint access);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool SetWaitableTimer(SafeWaitHandle timer, ref long dueTime, int period,
        IntPtr completionRoutine, IntPtr argument, [MarshalAs(UnmanagedType.Bool)] bool resume);
}
