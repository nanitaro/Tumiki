// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using Tumiki.Core.Devices;
using Tumiki.Audio.Resources;

namespace Tumiki.Audio.Devices.ProcessLoopback;

/// <summary>プロセスループバックで、何を録るか。</summary>
public enum ProcessLoopbackKind
{
    /// <summary>Tumiki (とその子プロセス) 以外の、すべての音。</summary>
    ExcludeSelf,

    /// <summary>指定したウィンドウのプロセス (とその子孫)。</summary>
    Window,

    /// <summary>指定した実行ファイル名のプロセス (とその子孫)。</summary>
    Executable,
}

/// <summary>
/// 対象の指定。AudioDeviceRef.Id に文字列で入れて、保存する (プロセスの番号は実行のたびに変わるので、見つけるための手がかりを持つ)。
/// 形式: "exclude-self" / "window:実行ファイル名|ウィンドウクラス|タイトル" / "exe:実行ファイル名"。
/// OS の仕様で、対象のプロセスは必ず子孫ごと扱われる (子プロセスだけを外すことはできない)。
/// </summary>
public sealed record ProcessLoopbackTarget(ProcessLoopbackKind Kind, string Executable = "", string WindowClass = "", string Title = "")
{
    const string ExcludeSelfId = "exclude-self";
    const string WindowPrefix = "window:";
    const string ExePrefix = "exe:";

    public static ProcessLoopbackTarget ExcludeSelf { get; } = new(ProcessLoopbackKind.ExcludeSelf);

    public static ProcessLoopbackTarget ForExecutable(string executable) => new(ProcessLoopbackKind.Executable, NormalizeExecutable(executable));

    public static ProcessLoopbackTarget ForWindow(string executable, string windowClass, string title) =>
        new(ProcessLoopbackKind.Window, NormalizeExecutable(executable), windowClass, title);

    /// <summary>実行ファイル名の比べ方をそろえる (パスを除き、小文字にして、.exe を付ける)。</summary>
    public static string NormalizeExecutable(string name)
    {
        var file = name.Trim().Trim('"');
        var slash = file.LastIndexOfAny(['\\', '/']);
        if (slash >= 0) file = file[(slash + 1)..];
        if (file.Length == 0) return "";
        if (!file.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) file += ".exe";
        return file.ToLowerInvariant();
    }

    public string ToId() => Kind switch
    {
        ProcessLoopbackKind.Window => $"{WindowPrefix}{Executable}|{WindowClass}|{Title}",
        ProcessLoopbackKind.Executable => $"{ExePrefix}{Executable}",
        _ => ExcludeSelfId,
    };

    /// <summary>画面に出す名前。</summary>
    public string Label => Kind switch
    {
        ProcessLoopbackKind.Window => string.Format(Strings.Loopback_TargetWindow, Executable, Title),
        ProcessLoopbackKind.Executable => string.Format(Strings.Loopback_TargetExecutable, Executable),
        _ => Strings.Loopback_TargetExcludeSelf,
    };

    public AudioDeviceRef ToDeviceRef() => new(AudioApi.WasapiProcessLoopback, ToId(), Label);

    /// <summary>Id から対象を読む。読めなければ null。</summary>
    public static ProcessLoopbackTarget? TryParse(string? id)
    {
        if (string.IsNullOrWhiteSpace(id)) return null;
        if (id == ExcludeSelfId) return ExcludeSelf;
        if (id.StartsWith(ExePrefix, StringComparison.Ordinal))
        {
            var exe = NormalizeExecutable(id[ExePrefix.Length..]);
            return exe.Length == 0 ? null : new ProcessLoopbackTarget(ProcessLoopbackKind.Executable, exe);
        }
        if (id.StartsWith(WindowPrefix, StringComparison.Ordinal))
        {
            // タイトルに '|' が入ることがあるので、最初の 2 つだけで区切る
            var parts = id[WindowPrefix.Length..].Split('|', 3);
            if (parts.Length != 3) return null;
            var exe = NormalizeExecutable(parts[0]);
            return exe.Length == 0 ? null : new ProcessLoopbackTarget(ProcessLoopbackKind.Window, exe, parts[1], parts[2]);
        }
        return null;
    }
}
