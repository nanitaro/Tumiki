// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Text.Json;
using System.Text.Json.Nodes;
using Tumiki.Audio.Nodes;
using Tumiki.Audio.Session;

namespace Tumiki.Tests;

public sealed class ProjectWorkspaceTests : IDisposable
{
    readonly string _folder = Path.Combine(AppContext.BaseDirectory, "ProjectWorkspaceTests-" + Guid.NewGuid().ToString("N"));
    readonly GraphSession _session = new();
    readonly ProjectWorkspace _workspace;

    public ProjectWorkspaceTests()
    {
        Directory.CreateDirectory(_folder);
        _workspace = new ProjectWorkspace(_session, Path.Combine(_folder, "UserData"));
    }

    [Fact]
    public void 保存した内容を開くと_保存先とグラフを復元し_変更の印が消える()
    {
        var node = _session.AddNode(GainNode.TypeId, 12, 34, new JsonObject { ["gainDb"] = -6.0 });
        _session.History.MarkModified();
        var path = Path.Combine(_folder, "song.tumiki");

        _workspace.SaveTo(path);
        Assert.Equal(path, _workspace.FilePath);
        Assert.False(_session.History.IsModified);

        _session.RemoveNode(node.Id);
        _session.History.MarkModified();
        Assert.Empty(_workspace.Load(_workspace.ReadFile(path), path));

        var restored = Assert.Single(_session.Graph.Nodes);
        Assert.Equal(node.Id, restored.Id);
        Assert.Equal(12, restored.X);
        Assert.Equal(-6, restored.Settings["gainDb"]!.GetValue<double>());
        Assert.Equal(path, _workspace.FilePath);
        Assert.False(_session.History.IsModified);
        Assert.False(_workspace.ShouldAutoSave(hasPluginNodes: true));
    }

    [Fact]
    public void 保存に失敗したら_前の保存先と未保存の印を保つ()
    {
        var path = Path.Combine(_folder, "song.tumiki");
        _workspace.SaveTo(path);
        _session.History.MarkModified();

        // ファイルの代わりに既存のディレクトリを指定し、確実に書き込みを失敗させる。
        Assert.Throws<UnauthorizedAccessException>(() => _workspace.SaveTo(_folder));

        Assert.Equal(path, _workspace.FilePath);
        Assert.True(_session.History.IsModified);
    }

    [Fact]
    public void 壊れたファイルの読み取りに失敗しても_今のグラフと保存先は変わらない()
    {
        var node = _session.AddNode(GainNode.TypeId, 0, 0);
        var path = Path.Combine(_folder, "song.tumiki");
        _workspace.SaveTo(path);
        var broken = Path.Combine(_folder, "broken.tumiki");
        File.WriteAllText(broken, "{");

        Assert.Throws<JsonException>(() => _workspace.ReadFile(broken));

        Assert.Equal(path, _workspace.FilePath);
        Assert.Same(node, Assert.Single(_session.Graph.Nodes));
        Assert.False(_session.History.IsModified);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void 自動保存から復元すると_元の保存先と内容を戻し_元のファイルには書き戻さない(bool hasOriginal)
    {
        string? original = hasOriginal ? Path.Combine(_folder, "original.tumiki") : null;
        if (original != null) _workspace.SaveTo(original);
        var originalText = original == null ? null : File.ReadAllText(original);
        var node = _session.AddNode(GainNode.TypeId, 0, 0);
        _workspace.SaveAutomatically();
        var autosavePath = Assert.Single(Directory.GetFiles(_workspace.AutoSave.Directory, "*.tumiki"));
        var entry = new AutoSaveEntry(autosavePath, original, DateTime.Now, Environment.ProcessId);
        _workspace.New();

        Assert.Empty(_workspace.Recover(entry));

        Assert.Equal(original, _workspace.FilePath);
        Assert.Equal(node.Id, Assert.Single(_session.Graph.Nodes).Id);
        Assert.True(_session.History.IsModified);
        if (original != null) Assert.Equal(originalText, File.ReadAllText(original));
    }

    [Fact]
    public void 新規作成すると_保存先とグラフを消し_最近のファイルとオーディオ設定を保つ()
    {
        var path = Path.Combine(_folder, "song.tumiki");
        _session.AddNode(GainNode.TypeId, 0, 0);
        _workspace.SaveTo(path);
        _workspace.Recent.Add(path);
        _workspace.Recent.OpenLastOnStartup = true;
        _workspace.SaveRecentFiles();
        var settings = _session.Settings;

        _workspace.New();

        Assert.Null(_workspace.FilePath);
        Assert.Empty(_session.Graph.Nodes);
        Assert.Same(settings, _session.Settings);
        Assert.False(_session.History.IsModified);
        Assert.False(_workspace.ShouldAutoSave(hasPluginNodes: true));
        var reopened = new ProjectWorkspace(_session, Path.Combine(_folder, "UserData"));
        Assert.Equal(path, Assert.Single(reopened.Recent.Files));
        Assert.True(reopened.Recent.OpenLastOnStartup);
    }

    public void Dispose()
    {
        _session.Dispose();
        if (Directory.Exists(_folder) && Path.GetFullPath(_folder).StartsWith(AppContext.BaseDirectory, StringComparison.OrdinalIgnoreCase))
            Directory.Delete(_folder, recursive: true);
    }
}
