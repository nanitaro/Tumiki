// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Runtime.InteropServices;
using System.Text;

namespace Tumiki.Audio.Devices.ProcessLoopback;

/// <summary>実行中のプロセス 1 つ (実行ファイル名は、パスなしで小文字)。</summary>
public sealed record ProcessEntry(int Pid, int ParentPid, string Executable);

/// <summary>表示中の最上位のウィンドウ 1 つ。</summary>
public sealed record WindowEntry(nint Handle, int Pid, string Executable, string WindowClass, string Title)
{
    public string Label => $"{Executable} - {Title}";
}

/// <summary>プロセスループバックの録り方: どのモードで、どのプロセスの木を対象にするか。</summary>
/// <param name="Exclude">true なら、RootPids の木以外を録る。false なら、RootPids の木だけを録る。</param>
public sealed record ProcessLoopbackPlan(bool Exclude, IReadOnlyList<int> RootPids)
{
    /// <summary>対象が見つからなかった (Exclude でなく、根が 0 個)。</summary>
    public bool IsWaiting => !Exclude && RootPids.Count == 0;
}

/// <summary>
/// プロセスとウィンドウの一覧と、「対象の指定」から、録る対象の根 (PID) を決める。
/// 決め方は、取った一覧だけを見る関数にしてあり、一覧を作り物にして試せる。
/// </summary>
public static class ProcessCatalog
{
    /// <summary>指定から、録り方を決める。</summary>
    public static ProcessLoopbackPlan Plan(ProcessLoopbackTarget target, IReadOnlyList<ProcessEntry> processes, IReadOnlyList<WindowEntry> windows, int selfPid)
    {
        switch (target.Kind)
        {
            case ProcessLoopbackKind.ExcludeSelf:
                return new ProcessLoopbackPlan(true, [selfPid]);

            case ProcessLoopbackKind.Window:
            {
                var pid = FindWindow(target, windows, selfPid)?.Pid;
                return new ProcessLoopbackPlan(false, pid is { } p ? [p] : []);
            }

            default:
                return new ProcessLoopbackPlan(false, FindRoots(target.Executable, processes, selfPid));
        }
    }

    /// <summary>
    /// 実行ファイル名が合うプロセスのうち、親も合うものを除いた根。根の木に、合う子孫は入っているので、
    /// 同じ音を二重に録らずに済む。Tumiki 自身の木のプロセスは、対象にしない。
    /// </summary>
    public static IReadOnlyList<int> FindRoots(string executable, IReadOnlyList<ProcessEntry> processes, int selfPid)
    {
        var name = ProcessLoopbackTarget.NormalizeExecutable(executable);
        if (name.Length == 0) return [];
        var matching = processes.Where(p => p.Executable == name && !IsInTree(p.Pid, selfPid, processes)).ToList();
        var matchingPids = matching.Select(p => p.Pid).ToHashSet();
        return [.. matching.Where(p => !matchingPids.Contains(p.ParentPid)).Select(p => p.Pid).Order()];
    }

    /// <summary>実行ファイル名とクラスが合うウィンドウから、タイトルが一致するものを優先して選ぶ。</summary>
    public static WindowEntry? FindWindow(ProcessLoopbackTarget target, IReadOnlyList<WindowEntry> windows, int selfPid)
    {
        var candidates = windows.Where(w => w.Pid != selfPid && w.Executable == target.Executable
            && (target.WindowClass.Length == 0 || w.WindowClass == target.WindowClass)).ToList();
        return candidates.FirstOrDefault(w => w.Title == target.Title) ?? candidates.FirstOrDefault();
    }

    /// <summary>pid が、root の木 (root 自身と、その子孫) に入っているか。</summary>
    public static bool IsInTree(int pid, int root, IReadOnlyList<ProcessEntry> processes)
    {
        var parents = processes.GroupBy(p => p.Pid).ToDictionary(g => g.Key, g => g.First().ParentPid);
        var current = pid;
        // 親の PID は、再利用されて輪になることがあるので、段数に上限をつける
        for (int depth = 0; depth < 64; depth++)
        {
            if (current == root) return true;
            if (!parents.TryGetValue(current, out var parent) || parent == current || parent == 0) return false;
            current = parent;
        }
        return false;
    }

    // ---- Win32 (一覧を取る) ----

    /// <summary>実行中のすべてのプロセス。</summary>
    public static IReadOnlyList<ProcessEntry> Snapshot()
    {
        var result = new List<ProcessEntry>();
        var snapshot = NativeMethods.CreateToolhelp32Snapshot(NativeMethods.Th32csSnapProcess, 0);
        if (snapshot == NativeMethods.InvalidHandle) return result;
        try
        {
            var entry = new NativeMethods.ProcessEntry32 { Size = (uint)Marshal.SizeOf<NativeMethods.ProcessEntry32>() };
            if (!NativeMethods.Process32First(snapshot, ref entry)) return result;
            do
            {
                result.Add(new ProcessEntry((int)entry.ProcessId, (int)entry.ParentProcessId, ProcessLoopbackTarget.NormalizeExecutable(entry.ExeFile)));
            }
            while (NativeMethods.Process32Next(snapshot, ref entry));
        }
        finally
        {
            NativeMethods.CloseHandle(snapshot);
        }
        return result;
    }

    /// <summary>
    /// 表示中の最上位のウィンドウ (タイトルがあり、所有者のない、隠されていないもの)。Tumiki 自身と、その子プロセスの窓は除く。
    /// </summary>
    public static IReadOnlyList<WindowEntry> EnumerateWindows(IReadOnlyList<ProcessEntry> processes, int selfPid)
    {
        var names = processes.GroupBy(p => p.Pid).ToDictionary(g => g.Key, g => g.First().Executable);
        var result = new List<WindowEntry>();
        var title = new StringBuilder(512);
        var className = new StringBuilder(256);

        NativeMethods.EnumWindows((handle, _) =>
        {
            if (!NativeMethods.IsWindowVisible(handle) || NativeMethods.GetWindow(handle, NativeMethods.GwOwner) != 0) return true;
            if (NativeMethods.DwmGetWindowAttribute(handle, NativeMethods.DwmwaCloaked, out int cloaked, sizeof(int)) == 0 && cloaked != 0) return true;

            NativeMethods.GetWindowThreadProcessId(handle, out var pid);
            if (!names.TryGetValue((int)pid, out var exe) || IsInTree((int)pid, selfPid, processes)) return true;

            title.Clear();
            NativeMethods.GetWindowText(handle, title, title.Capacity);
            if (title.Length == 0) return true;
            className.Clear();
            NativeMethods.GetClassName(handle, className, className.Capacity);
            result.Add(new WindowEntry(handle, (int)pid, exe, className.ToString(), title.ToString()));
            return true;
        }, 0);

        return [.. result.OrderBy(w => w.Executable).ThenBy(w => w.Title)];
    }

    static class NativeMethods
    {
        public const uint Th32csSnapProcess = 2;
        public const uint GwOwner = 4;
        public const uint DwmwaCloaked = 14;
        public static readonly nint InvalidHandle = -1;

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        public struct ProcessEntry32
        {
            public uint Size;
            public uint Usage;
            public uint ProcessId;
            public nuint DefaultHeapId;
            public uint ModuleId;
            public uint Threads;
            public uint ParentProcessId;
            public int PriorityClassBase;
            public uint Flags;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
            public string ExeFile;
        }

        public delegate bool EnumWindowsProc(nint handle, nint parameter);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern nint CreateToolhelp32Snapshot(uint flags, uint processId);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        public static extern bool Process32First(nint snapshot, ref ProcessEntry32 entry);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        public static extern bool Process32Next(nint snapshot, ref ProcessEntry32 entry);

        [DllImport("kernel32.dll")]
        public static extern bool CloseHandle(nint handle);

        [DllImport("user32.dll")]
        public static extern bool EnumWindows(EnumWindowsProc callback, nint parameter);

        [DllImport("user32.dll")]
        public static extern bool IsWindowVisible(nint handle);

        [DllImport("user32.dll")]
        public static extern nint GetWindow(nint handle, uint command);

        [DllImport("user32.dll")]
        public static extern uint GetWindowThreadProcessId(nint handle, out uint processId);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        public static extern int GetWindowText(nint handle, StringBuilder text, int maxCount);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        public static extern int GetClassName(nint handle, StringBuilder text, int maxCount);

        [DllImport("dwmapi.dll")]
        public static extern int DwmGetWindowAttribute(nint handle, uint attribute, out int value, int size);
    }
}
