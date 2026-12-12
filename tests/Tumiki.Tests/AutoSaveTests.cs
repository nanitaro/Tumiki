// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Text.Json.Nodes;
using Tumiki.Audio.Nodes;
using Tumiki.Audio.Session;
using Tumiki.Core.Project;

namespace Tumiki.Tests;

public sealed class AutoSaveTests : IDisposable
{
    readonly string _folder;

    public AutoSaveTests()
    {
        _folder = Path.Combine(AppContext.BaseDirectory, "AutoSaveTests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_folder);
    }

    public void Dispose()
    {
        if (Directory.Exists(_folder) && Path.GetFullPath(_folder).StartsWith(AppContext.BaseDirectory, StringComparison.OrdinalIgnoreCase))
            Directory.Delete(_folder, recursive: true);
    }

    /// <summary>動いていないプロセスが残した自動保存を、手で作る (異常終了の跡の代わり)。</summary>
    void WriteOrphan(int pid, string? originalPath, DateTime savedAt, ProjectDocument document)
    {
        File.WriteAllText(Path.Combine(_folder, $"autosave-{pid}.tumiki"), document.ToJson());
        File.WriteAllText(Path.Combine(_folder, $"autosave-{pid}.json"),
            new JsonObject { ["originalPath"] = originalPath, ["savedAt"] = savedAt, ["processId"] = pid }.ToJsonString());
    }

    /// <summary>まず使われていないプロセス ID (大きな数から探す)。</summary>
    static int UnusedPid()
    {
        for (int pid = 2_000_000_000; ; pid -= 4)
        {
            try { using var _ = System.Diagnostics.Process.GetProcessById(pid); }
            catch (ArgumentException) { return pid; }
        }
    }

    [Fact]
    public void 保存して読み戻せる_一時ファイルは残らない_自分のものは孤立とみなさない()
    {
        using var session = new GraphSession();
        var gain = session.AddNode(GainNode.TypeId, 10, 20, new JsonObject { ["gainDb"] = -3.0 });
        var store = new AutoSaveStore(_folder);

        store.Save(session.Save(), @"C:\work\song.tumiki");

        Assert.Empty(Directory.GetFiles(_folder, "*.tmp"));
        Assert.Equal(2, Directory.GetFiles(_folder).Length);
        // このプロセスは動いているので、異常終了の跡ではない
        Assert.Empty(store.FindOrphans());

        var path = Directory.GetFiles(_folder, "*.tumiki").Single();
        var loaded = AutoSaveStore.Load(new AutoSaveEntry(path, null, DateTime.Now, 0));
        Assert.Equal(gain.Id, loaded.Nodes.Single().Id);

        store.DeleteOwn();
        Assert.Empty(Directory.GetFiles(_folder));
    }

    [Fact]
    public void 動いていないプロセスの自動保存は_新しい順に孤立として見つかり_消せる()
    {
        var pid1 = UnusedPid();
        var pid2 = pid1 - 4;
        WriteOrphan(pid1, @"C:\a.tumiki", new DateTime(2026, 1, 1, 10, 0, 0), new ProjectDocument());
        WriteOrphan(pid2, null, new DateTime(2026, 1, 1, 12, 0, 0), new ProjectDocument());
        var store = new AutoSaveStore(_folder);

        var orphans = store.FindOrphans();

        Assert.Equal(2, orphans.Count);
        Assert.Equal(pid2, orphans[0].ProcessId);
        Assert.Null(orphans[0].OriginalPath);
        Assert.Equal(@"C:\a.tumiki", orphans[1].OriginalPath);

        foreach (var orphan in orphans) store.Delete(orphan);
        Assert.Empty(Directory.GetFiles(_folder));
    }

    [Fact]
    public void 情報のファイルがなくても_中身があれば見つかる()
    {
        var pid = UnusedPid();
        File.WriteAllText(Path.Combine(_folder, $"autosave-{pid}.tumiki"), new ProjectDocument().ToJson());

        var orphan = Assert.Single(new AutoSaveStore(_folder).FindOrphans());
        Assert.Null(orphan.OriginalPath);
    }

    [Fact]
    public void フォルダがなければ_何も見つからない()
    {
        Assert.Empty(new AutoSaveStore(Path.Combine(_folder, "none")).FindOrphans());
    }

    [Fact]
    public void スケジューラーは_間隔ごとに_変更があるかプラグインがあるときだけ保存する()
    {
        var scheduler = new AutoSaveScheduler(TimeSpan.FromMinutes(3));
        var t = new DateTime(2026, 1, 1, 0, 0, 0);

        Assert.False(scheduler.ShouldSave(t, 0, false));                  // 最初は時刻を覚えるだけ
        Assert.False(scheduler.ShouldSave(t.AddMinutes(1), 5, false));    // 間隔の前
        Assert.True(scheduler.ShouldSave(t.AddMinutes(3), 5, false));     // 変更あり
        Assert.False(scheduler.ShouldSave(t.AddMinutes(6), 5, false));    // 変更なし・プラグインなし
        Assert.True(scheduler.ShouldSave(t.AddMinutes(9), 5, true));      // プラグインがあれば保存する

        scheduler.Reset(t.AddMinutes(10), 8);
        Assert.False(scheduler.ShouldSave(t.AddMinutes(12), 9, false));   // 数え直した時刻から
        Assert.True(scheduler.ShouldSave(t.AddMinutes(13), 9, false));
    }

    [Fact]
    public void パッチの切り替えは_保存されていない状態にする()
    {
        using var session = new GraphSession();
        session.AddNode(GainNode.TypeId, 0, 0);
        session.AddPatch();
        session.History.MarkSaved();

        session.SwitchPatch(0);

        Assert.True(session.History.IsModified);
    }
}
