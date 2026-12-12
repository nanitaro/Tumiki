// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;
using Tumiki.Audio.Session;
using Tumiki.Core.Logging;
using Tumiki.Plugins;
using Tumiki.Resources;

namespace Tumiki.ViewModels;

/// <summary>「最近使ったファイル」のメニューの項目 1 つ。</summary>
/// <remarks>サブメニューは別の窓 (ポップアップ) に出るので、本体の DataContext を探さずに済むよう、開くコマンドを項目に持たせる。</remarks>
public sealed record RecentFileItem(string Path, string Header, System.Windows.Input.ICommand Open);

public sealed partial class MainViewModel
{
    readonly ProjectWorkspace _projectFiles;

    // ---- ファイル ----

    static string FileFilter => $"{Strings.Files_Filter}|*.tumiki|{Strings.Files_AllFilter}|*.*";

    [RelayCommand]
    void New()
    {
        if (!ConfirmDiscardChanges()) return;
        Editors.CloseAll();
        _projectFiles.New();
        UpdateTitle();
        RebuildAll();
        SyncPatches();
    }

    [RelayCommand]
    void Open()
    {
        if (!ConfirmDiscardChanges()) return;
        var dialog = new OpenFileDialog { ClientGuid = FileDialogClientGuids.Project, Filter = FileFilter };
        if (dialog.ShowDialog() == true) OpenFile(dialog.FileName);
    }

    /// <summary>
    /// 保存していない変更があれば、保存するか尋ねる。続けてよければ true (保存した、保存しないを選んだ、変更がない)。
    /// プラグインの画面だけで変えた分は、変更として分からないので尋ねない。
    /// </summary>
    public bool ConfirmDiscardChanges()
    {
        if (!_session.History.IsModified) return true;
        var name = _projectFiles.FilePath == null ? Strings.Files_UntitledProject : Path.GetFileName(_projectFiles.FilePath);
        var answer = MessageBox.Show(string.Format(Strings.Files_SaveChanges, name), "Tumiki", MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
        return answer switch
        {
            MessageBoxResult.Yes => SaveCore(),
            MessageBoxResult.No => true,
            _ => false,
        };
    }

    public void OpenFile(string path)
    {
        try
        {
            var document = _projectFiles.ReadFile(path, out var contentHash);
            // 他人から受け取ったファイルで、録音の待機・OSC の公開・ネットワーク上のファイルが、そのまま効かないよう、開く前に尋ねる
            var issues = _projectFiles.FindOpenIssues(path, contentHash, document);
            var safe = false;
            if (issues.Count > 0)
            {
                switch (Views.ProjectOpenCheckWindow.Ask(Path.GetFileName(path), issues))
                {
                    case Views.ProjectOpenChoice.Cancel:
                        return;
                    case Views.ProjectOpenChoice.Safe:
                        ProjectOpenCheck.MakeSafe(document);
                        safe = true;
                        break;
                    default:
                        _projectFiles.TrustedProjects.Trust(path, contentHash);
                        break;
                }
            }
            Editors.CloseAll();
            var warnings = _projectFiles.Load(document, path).Concat(UnverifiedPluginWarnings(document)).ToList();
            if (safe) AppLog.Info("プロジェクト", $"安全に開きました (確認した項目 {issues.Count} 件): {path}");
            UpdateTitle();
            RebuildAll();
            SyncPatches();
            RememberRecent(path);
            AppLog.Info("プロジェクト", $"開きました: {path} (ノード {_session.Graph.Nodes.Count} 個、警告 {warnings.Count} 件)");
            foreach (var warning in warnings) AppLog.Warning("プロジェクト", warning);
            if (warnings.Count > 0) MessageBox.Show(string.Join(Environment.NewLine, warnings), Strings.Files_LoadWarnings, MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        catch (Exception ex)
        {
            AppLog.Error("プロジェクト", $"開けませんでした: {path}", ex);
            MessageBox.Show(ex.Message, Strings.Files_OpenFailed, MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    /// <summary>
    /// 読み込まなかった (スキャンで見つけたものでも、許可したものでもない) プラグインの知らせ。全パッチとサブグラフの中まで見る。
    /// サブグラフの中のものは、設定欄に出ないので、許可するには、まとめをほどくか、検索フォルダに足してスキャンし直す。
    /// </summary>
    static IEnumerable<string> UnverifiedPluginWarnings(Tumiki.Core.Project.ProjectDocument document) =>
        ProjectOpenCheck.EnumerateNodes(document)
            .Where(n => PluginNodes.FormatOf(n.TypeId) is { } format && !PluginNodes.Trust.IsTrusted(format, n.Settings))
            .Select(n => n.Settings["path"]?.GetValue<string>() ?? "")
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(p => string.Format(Strings.Files_UntrustedPlugin, p));

    [RelayCommand]
    void Save() => SaveCore();

    [RelayCommand]
    void SaveAs() => SaveAsCore();

    /// <summary>上書き保存する (名前がなければ、名前を付けて保存)。保存できたら true。</summary>
    bool SaveCore() => _projectFiles.FilePath == null ? SaveAsCore() : SaveTo(_projectFiles.FilePath);

    bool SaveAsCore()
    {
        var dialog = new SaveFileDialog { ClientGuid = FileDialogClientGuids.Project, Filter = FileFilter, DefaultExt = ".tumiki" };
        return dialog.ShowDialog() == true && SaveTo(dialog.FileName);
    }

    bool SaveTo(string path)
    {
        try
        {
            _projectFiles.SaveTo(path);
            UpdateTitle();
            RememberRecent(path);
            AppLog.Info("プロジェクト", $"保存しました: {path}");
            return true;
        }
        catch (Exception ex)
        {
            AppLog.Error("プロジェクト", $"保存できませんでした: {path}", ex);
            MessageBox.Show(ex.Message, Strings.Files_SaveFailed, MessageBoxButton.OK, MessageBoxImage.Error);
            return false;
        }
    }

    void UpdateTitle()
    {
        var name = _projectFiles.FilePath == null ? null : Path.GetFileName(_projectFiles.FilePath);
        var mark = _session.History.IsModified ? "*" : "";
        Title = name == null ? (mark.Length > 0 ? Strings.Main_UntitledTitle : "Tumiki") : $"{name}{mark} - Tumiki";
    }

    // ---- 最近使ったファイル ----

    /// <summary>メニューに出す、最近使ったファイル (新しい順。見出しは番号とファイル名、ツールチップはフルパス)。</summary>
    public ObservableCollection<RecentFileItem> RecentFileItems { get; } = [];

    public bool HasRecentFiles => RecentFileItems.Count > 0;

    /// <summary>起動したときに、前回のプロジェクトを開く。</summary>
    public bool OpenLastOnStartup
    {
        get => _projectFiles.Recent.OpenLastOnStartup;
        set
        {
            if (_projectFiles.Recent.OpenLastOnStartup == value) return;
            _projectFiles.Recent.OpenLastOnStartup = value;
            SaveRecentFiles();
            OnPropertyChanged();
        }
    }

    [RelayCommand]
    void OpenRecent(string? path)
    {
        if (path == null) return;
        if (!File.Exists(path))
        {
            // 消されたり動かされたりしたファイルは、一覧から外す
            _projectFiles.Recent.Remove(path);
            SaveRecentFiles();
            SyncRecentFiles();
            Message = string.Format(Strings.Files_RecentMissing, path);
            return;
        }
        if (!ConfirmDiscardChanges()) return;
        OpenFile(path);
    }

    [RelayCommand]
    void ClearRecentFiles()
    {
        _projectFiles.Recent.Files.Clear();
        SaveRecentFiles();
        SyncRecentFiles();
    }

    void RememberRecent(string path)
    {
        _projectFiles.Recent.Add(path);
        SaveRecentFiles();
        SyncRecentFiles();
    }

    void SaveRecentFiles()
    {
        try { _projectFiles.SaveRecentFiles(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Message = string.Format(Strings.Files_RecentSaveFailed, ex.Message);
        }
    }

    void SyncRecentFiles()
    {
        RecentFileItems.Clear();
        for (int i = 0; i < _projectFiles.Recent.Files.Count; i++)
        {
            var path = _projectFiles.Recent.Files[i];
            // 番号は、アクセスキー (Alt+F → 1 など) で選べるように、1〜9 と 0 にする
            var key = i < 9 ? (i + 1).ToString() : "0";
            RecentFileItems.Add(new RecentFileItem(path, $"_{key} {Path.GetFileName(path).Replace("_", "__")}", OpenRecentCommand));
        }
        OnPropertyChanged(nameof(HasRecentFiles));
    }

    // ---- 自動保存と復旧 ----

    bool HasPluginNodes => _session.Graph.Nodes.Any(n => PluginNodes.IsPluginType(n.TypeId));

    void AutoSaveIfNeeded()
    {
        if (_projectFiles.ShouldAutoSave(HasPluginNodes)) AutoSave();
    }

    /// <summary>今の状態を自動保存のファイルに書く。失敗しても、警告欄に出して続ける。</summary>
    void AutoSave()
    {
        try
        {
            _projectFiles.SaveAutomatically();
        }
        catch (Exception ex)
        {
            AppLog.Error("プロジェクト", "自動保存できませんでした", ex);
            Message = string.Format(Strings.Files_AutoSaveFailed, ex.Message);
        }
    }

    /// <summary>処理されなかった例外で落ちる前に、できるだけ今の状態を残す。</summary>
    public void EmergencySave()
    {
        AppLog.Warning("プロジェクト", "処理されなかった例外のため、自動保存に残します");
        AutoSave();
    }

    /// <summary>
    /// 起動したとき: 前回正常に終了しなかった跡 (自動保存) があれば、復元するか尋ねる。復元しなければ、引数のファイルを開く。
    /// </summary>
    public void RecoverOrOpen(string? path)
    {
        ReportCrashedPlugins();
        IReadOnlyList<AutoSaveEntry> orphans;
        try
        {
            orphans = _projectFiles.AutoSave.FindOrphans();
        }
        catch (Exception ex)
        {
            Message = string.Format(Strings.Files_AutoSaveCheckFailed, ex.Message);
            orphans = [];
        }

        if (orphans.Count > 0)
        {
            var latest = orphans[0];
            var original = latest.OriginalPath ?? Strings.Files_UnsavedNew;
            var answer = MessageBox.Show(
                string.Format(Strings.Files_RestorePrompt, latest.SavedAt, original).Replace("\n", Environment.NewLine),
                Strings.Files_RestoreTitle, MessageBoxButton.YesNo, MessageBoxImage.Question);
            var recovered = answer == MessageBoxResult.Yes && Recover(latest);
            foreach (var orphan in orphans)
            {
                try { _projectFiles.AutoSave.Delete(orphan); }
                catch (IOException) { }
            }
            if (recovered) return;
        }

        if (path != null) OpenFile(path);
        else if (_projectFiles.Recent.OpenLastOnStartup && _projectFiles.Recent.Files.FirstOrDefault() is { } last)
        {
            if (File.Exists(last)) OpenFile(last);
            else Message = string.Format(Strings.Files_LastMissing, last);
        }
    }

    bool Recover(AutoSaveEntry entry)
    {
        try
        {
            var warnings = _projectFiles.Recover(entry);
            UpdateTitle();
            RebuildAll();
            SyncPatches();
            // 復元したものを、すぐにこのプロセスの自動保存として残す (次に落ちても失わないように)
            AutoSave();
            Message = _projectFiles.FilePath == null
                ? Strings.Files_RestoredNew
                : Strings.Files_RestoredOriginal;
            if (warnings.Count > 0) MessageBox.Show(string.Join(Environment.NewLine, warnings), Strings.Files_LoadWarnings, MessageBoxButton.OK, MessageBoxImage.Warning);
            return true;
        }
        catch (Exception ex)
        {
            MessageBox.Show(ex.Message, Strings.Files_RestoreFailed, MessageBoxButton.OK, MessageBoxImage.Error);
            return false;
        }
    }

}
