// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Windows;
using Tumiki.Audio.Session;
using Tumiki.Resources;

namespace Tumiki.Views;

/// <summary>開くときの確認で選んだこと。</summary>
public enum ProjectOpenChoice
{
    Cancel,
    Safe,
    AsIs,
}

/// <summary>プロジェクトを開く前に、注意が要る設定 (<see cref="ProjectOpenCheck"/>) を並べて、開き方を尋ねる。</summary>
public partial class ProjectOpenCheckWindow : Window
{
    sealed record Item(string Title, string Detail);

    public ProjectOpenCheckWindow(string fileName, IReadOnlyList<ProjectOpenIssue> issues)
    {
        InitializeComponent();
        _title.Text = fileName;
        _list.ItemsSource = issues.Select(ToItem).ToList();
    }

    public ProjectOpenChoice Choice { get; private set; } = ProjectOpenChoice.Cancel;

    static Item ToItem(ProjectOpenIssue issue) => issue.Kind switch
    {
        ProjectOpenIssueKind.ArmedRecorder => new Item(string.Format(Strings.OpenCheck_ArmedRecorder, issue.NodeName), string.Format(Strings.OpenCheck_SaveTo, issue.Detail)),
        ProjectOpenIssueKind.RemoteOsc => new Item(Strings.OpenCheck_RemoteOsc, issue.Detail),
        // URL は、どの開き方でも読み込まないので、認証情報の注意ではなく、読まないことを伝える
        _ when ProjectOpenCheck.IsUrl(issue.Detail) => new Item(string.Format(Strings.OpenCheck_Url, issue.NodeName), issue.Detail),
        _ => new Item(string.Format(Strings.OpenCheck_NetworkFile, issue.NodeName), issue.Detail),
    };

    void OnSafe(object sender, RoutedEventArgs e)
    {
        Choice = ProjectOpenChoice.Safe;
        DialogResult = true;
    }

    void OnAsIs(object sender, RoutedEventArgs e)
    {
        Choice = ProjectOpenChoice.AsIs;
        DialogResult = true;
    }

    /// <summary>窓を出して選ばせる。</summary>
    public static ProjectOpenChoice Ask(string fileName, IReadOnlyList<ProjectOpenIssue> issues)
    {
        var window = new ProjectOpenCheckWindow(fileName, issues) { Owner = Application.Current?.MainWindow };
        window.ShowDialog();
        return window.Choice;
    }
}
