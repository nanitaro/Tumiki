// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using Tumiki.Audio.Nodes;
using Tumiki.Core.Project;

namespace Tumiki.Audio.Session;

/// <summary>
/// プロジェクトの保存先、最近使ったファイル、自動保存を管理する。
/// 読み込み前にエディタを閉じたり、結果を画面に知らせたりするのは呼び出し側が行う。
/// </summary>
public sealed class ProjectWorkspace
{
    readonly GraphSession _session;
    readonly string _recentPath;
    readonly AutoSaveScheduler _scheduler = new(TimeSpan.FromMinutes(3));

    public ProjectWorkspace(GraphSession session, string userDataDirectory)
    {
        _session = session;
        _recentPath = Path.Combine(userDataDirectory, "recent.json");
        Recent = RecentFiles.Load(_recentPath);
        AutoSave = new AutoSaveStore(Path.Combine(userDataDirectory, "autosave"));
        TrustedProjects = new TrustedProjectStore(Path.Combine(userDataDirectory, "trustedprojects.json"));
    }

    public string? FilePath { get; private set; }

    public RecentFiles Recent { get; }

    public AutoSaveStore AutoSave { get; }

    /// <summary>開くときの確認を出さなくてよいファイル (自分で保存したもの、「そのまま開く」を選んだもの)。</summary>
    public TrustedProjectStore TrustedProjects { get; }

    /// <summary>読み込みに失敗したときは、今のグラフとエディタを残せるよう、適用と分ける。</summary>
    public ProjectDocument ReadFile(string path) => ReadFile(path, out _);

    /// <summary>読み込み、中身のハッシュ (<see cref="TrustedProjectStore"/> と比べる) も返す。読むのは 1 回だけ (比べた中身と、開く中身を同じにするため)。</summary>
    public ProjectDocument ReadFile(string path, out string contentHash)
    {
        var bytes = File.ReadAllBytes(path);
        contentHash = TrustedProjectStore.Hash(bytes);
        // File.ReadAllText と同じく、BOM から文字コードを決める
        using var reader = new StreamReader(new MemoryStream(bytes), System.Text.Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        var document = ProjectDocument.FromJson(reader.ReadToEnd());
        // 開く前の確認の窓に出るノード名も、表示言語にそろえる (GraphSession.Load でも行うが、確認はその前に出る)
        NodeDefaultNames.LocalizeDocument(document);
        return document;
    }

    /// <summary>
    /// 開く前に知らせる項目 (<see cref="ProjectOpenCheck"/>)。信頼したファイル (パスと中身が、覚えたものと同じ) なら、空。
    /// </summary>
    public IReadOnlyList<ProjectOpenIssue> FindOpenIssues(string path, string contentHash, ProjectDocument document) =>
        TrustedProjects.IsTrusted(path, contentHash) ? [] : ProjectOpenCheck.Find(document);

    public IReadOnlyList<string> Load(ProjectDocument document, string path)
    {
        var warnings = _session.Load(document);
        FilePath = path;
        ResetAutoSave();
        return warnings;
    }

    public void New()
    {
        _session.New();
        FilePath = null;
        ResetAutoSave();
    }

    public void SaveTo(string path)
    {
        // 書き込みに成功してから保存先と変更の印を更新する。
        var bytes = System.Text.Encoding.UTF8.GetBytes(_session.Save().ToJson());
        File.WriteAllBytes(path, bytes);
        // 自分で保存したものは、次に開くときに確認を出さない (自動保存は、元のファイルではないので覚えない)
        TrustedProjects.Trust(path, TrustedProjectStore.Hash(bytes));
        FilePath = path;
        _session.History.MarkSaved();
        ResetAutoSave();
    }

    public void SaveRecentFiles() => Recent.Save(_recentPath);

    public bool ShouldAutoSave(bool hasPluginNodes) =>
        _scheduler.ShouldSave(DateTime.Now, _session.History.ChangeCount, hasPluginNodes);

    public void SaveAutomatically() => AutoSave.Save(_session.Save(), FilePath);

    public IReadOnlyList<string> Recover(AutoSaveEntry entry)
    {
        var warnings = _session.Load(AutoSaveStore.Load(entry));
        FilePath = entry.OriginalPath;
        // 復元した内容は、元のファイルにはまだ書き戻していない。
        _session.History.MarkModified();
        return warnings;
    }

    void ResetAutoSave() => _scheduler.Reset(DateTime.Now, _session.History.ChangeCount);
}
