// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Diagnostics;
using System.Text.Json;
using Tumiki.Core.Project;

namespace Tumiki.Audio.Session;

/// <summary>自動保存 1 つ分の情報。</summary>
public sealed record AutoSaveEntry(string ProjectPath, string? OriginalPath, DateTime SavedAt, int ProcessId);

/// <summary>
/// 自動保存のファイルを扱う。ファイル名にプロセス ID を入れるので、同時に起動した別の Tumiki の自動保存と混ざらない。
/// 起動したときに、動いていないプロセスの自動保存 (= 正常に終了しなかった跡) を探して、復元に使う。
/// </summary>
public sealed class AutoSaveStore(string directory)
{
    static readonly JsonSerializerOptions s_options = new() { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    sealed class Meta
    {
        public string? OriginalPath { get; set; }
        public DateTime SavedAt { get; set; }
        public int ProcessId { get; set; }
    }

    public string Directory { get; } = directory;

    static int CurrentProcessId => Environment.ProcessId;

    string ProjectPathOf(int pid) => Path.Combine(Directory, $"autosave-{pid}.tumiki");

    static string MetaPathOf(string projectPath) => Path.ChangeExtension(projectPath, ".json");

    /// <summary>
    /// このプロセスの自動保存を書く。途中で落ちても前の自動保存が壊れないよう、一時ファイルに書いてから置き換える。
    /// 中身は先に、元のパスなどの情報は後に書く (情報だけ新しくて中身が古い、ということがないように)。
    /// </summary>
    public void Save(ProjectDocument document, string? originalPath, DateTime? now = null)
    {
        System.IO.Directory.CreateDirectory(Directory);
        var projectPath = ProjectPathOf(CurrentProcessId);
        WriteReplacing(projectPath, document.ToJson());
        var meta = new Meta { OriginalPath = originalPath, SavedAt = now ?? DateTime.Now, ProcessId = CurrentProcessId };
        WriteReplacing(MetaPathOf(projectPath), JsonSerializer.Serialize(meta, s_options));
    }

    static void WriteReplacing(string path, string text)
    {
        var temp = path + ".tmp";
        File.WriteAllText(temp, text);
        File.Move(temp, path, overwrite: true);
    }

    /// <summary>動いていないプロセスが残した自動保存を、新しい順に返す。</summary>
    public IReadOnlyList<AutoSaveEntry> FindOrphans()
    {
        if (!System.IO.Directory.Exists(Directory)) return [];
        var result = new List<AutoSaveEntry>();
        foreach (var projectPath in System.IO.Directory.GetFiles(Directory, "autosave-*.tumiki"))
        {
            var entry = ReadEntry(projectPath);
            if (entry == null || IsRunning(entry.ProcessId)) continue;
            result.Add(entry);
        }
        return [.. result.OrderByDescending(e => e.SavedAt)];
    }

    static AutoSaveEntry? ReadEntry(string projectPath)
    {
        var name = Path.GetFileNameWithoutExtension(projectPath);
        if (!int.TryParse(name["autosave-".Length..], out var pid)) return null;
        Meta? meta = null;
        try
        {
            var metaPath = MetaPathOf(projectPath);
            if (File.Exists(metaPath)) meta = JsonSerializer.Deserialize<Meta>(File.ReadAllText(metaPath), s_options);
        }
        catch (JsonException)
        {
            // 情報が壊れていても、中身は復元できるかもしれないので、時刻はファイルの更新時刻で代用する
        }
        return new AutoSaveEntry(projectPath, meta?.OriginalPath, meta?.SavedAt ?? File.GetLastWriteTime(projectPath), pid);
    }

    /// <summary>そのプロセス ID の Tumiki が動いているか (ID が別のプログラムに再利用されていれば、動いていないとみなす)。</summary>
    static bool IsRunning(int pid)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            using var current = Process.GetCurrentProcess();
            return !process.HasExited && process.ProcessName == current.ProcessName;
        }
        catch (ArgumentException)
        {
            return false;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    public static ProjectDocument Load(AutoSaveEntry entry) => ProjectDocument.FromJson(File.ReadAllText(entry.ProjectPath));

    public void Delete(AutoSaveEntry entry) => DeleteFiles(entry.ProjectPath);

    /// <summary>このプロセスの自動保存を消す (正常に終了したとき)。</summary>
    public void DeleteOwn() => DeleteFiles(ProjectPathOf(CurrentProcessId));

    void DeleteFiles(string projectPath)
    {
        // 自動保存のフォルダの外は、決して消さない
        if (!Path.GetFullPath(projectPath).StartsWith(Path.GetFullPath(Directory), StringComparison.OrdinalIgnoreCase)) return;
        foreach (var path in new[] { projectPath, projectPath + ".tmp", MetaPathOf(projectPath), MetaPathOf(projectPath) + ".tmp" })
            if (File.Exists(path)) File.Delete(path);
    }
}

/// <summary>
/// 自動保存するかどうかを決める。一定の間隔ごとに、前回から編集されたか、プラグインのノードがある
/// (プラグインの画面での変更は履歴に出ないので、変わったかが分からない) ときだけ保存する。
/// </summary>
public sealed class AutoSaveScheduler(TimeSpan interval)
{
    DateTime? _last;
    long _lastChangeCount = -1;

    public TimeSpan Interval { get; } = interval;

    /// <summary>今保存すべきか。最初の呼び出しは、時刻を覚えるだけで保存しない (起動直後に保存しないため)。</summary>
    public bool ShouldSave(DateTime now, long changeCount, bool hasPluginNodes)
    {
        if (_last == null)
        {
            _last = now;
            _lastChangeCount = changeCount;
            return false;
        }
        if (now - _last < Interval) return false;
        _last = now;
        if (changeCount == _lastChangeCount && !hasPluginNodes) return false;
        _lastChangeCount = changeCount;
        return true;
    }

    /// <summary>手で保存したり、読み込んだりしたので、そこから数え直す。</summary>
    public void Reset(DateTime now, long changeCount)
    {
        _last = now;
        _lastChangeCount = changeCount;
    }
}
