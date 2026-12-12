// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Runtime.ExceptionServices;
using System.IO;
using System.Text.Json.Nodes;
using System.Windows.Controls;
using NAudio.Wave;
using Tumiki.Audio.Nodes;
using Tumiki.Audio.Session;
using Tumiki.Views;

namespace Tumiki.Ui.Tests;

public sealed class SoundFontCatalogWindowTests
{
    [Fact]
    public void 一覧は検索と詳細表示ができ_選択しても設定と発音状態を変えない() => WithNode((session, id, node) =>
    {
        var saved = session.CaptureNode(id).Settings;
        var window = new SoundFontCatalogWindow(session, id, node);
        try
        {
            var grid = (DataGrid)window.FindName("Entries");
            var search = (TextBox)window.FindName("Search");
            var detail = (TextBox)window.FindName("Detail");
            Assert.True(grid.IsReadOnly);
            Assert.Equal(3, grid.Items.Count);
            Assert.Contains("音源構成一覧", window.Title);
            search.Text = "MISSING.WAV";
            Assert.Single(grid.Items.Cast<object>());
            grid.SelectedIndex = 0;
            Assert.Contains("sample=missing.wav", detail.Text);
            search.Text = "キー以外の存在しない条件";
            Assert.Empty(grid.Items.Cast<object>());
            search.Text = "";
            Assert.Equal(3, grid.Items.Count);
            Assert.Equal(0, node.ActiveVoiceCount);
            Assert.True(JsonNode.DeepEquals(saved, session.CaptureNode(id).Settings));
        }
        finally { window.Close(); }
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void 音量操作では一覧を維持し_再読み込みや削除では閉じる(bool remove) => WithNode((session, id, node) =>
    {
        var window = new SoundFontCatalogWindow(session, id, node);
        bool closed = false;
        window.Closed += (_, _) => closed = true;
        try
        {
            var settings = session.CaptureNode(id).Settings;
            settings["gainDb"] = -6;
            session.UpdateNodeSettings(id, settings);
            Assert.False(closed);
            if (remove) session.RemoveNode(id);
            else session.UpdateNodeSettings(id, settings, forceReload: true);
            Assert.True(closed);
            // 閉じた画面へのセッションイベントが残っていないことも確認。
            if (!remove) session.RemoveNode(id);
        }
        finally { if (!closed) window.Close(); }
    });

    static void WithNode(Action<GraphSession, Guid, SoundFontNode> test)
    {
        Exception? error = null;
        var thread = new Thread(() =>
        {
            string folder = Path.Combine(AppContext.BaseDirectory, "SoundFontCatalogUi-" + Guid.NewGuid().ToString("N"));
            try
            {
                Directory.CreateDirectory(folder);
                using (var writer = new WaveFileWriter(Path.Combine(folder, "sample.wav"), WaveFormat.CreateIeeeFloatWaveFormat(48000, 1)))
                    writer.WriteSamples(new float[480], 0, 480);
                string path = Path.Combine(folder, "test.sfz");
                File.WriteAllText(path, "<region> sample=sample.wav key=60\n<region> sample=missing.wav\n<region> sample=sample.wav end=-1");
                using var session = new GraphSession();
                var model = session.AddNode(SoundFontNode.TypeId, 0, 0, new() { ["path"] = path });
                test(session, model.Id, Assert.IsType<SoundFontNode>(session.GetNode(model.Id)));
            }
            catch (Exception ex) { error = ex; }
            finally
            {
                if (Path.GetFullPath(folder).StartsWith(AppContext.BaseDirectory, StringComparison.OrdinalIgnoreCase))
                    Directory.Delete(folder, recursive: true);
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(30)), "一覧画面のテストが完了しませんでした。");
        if (error != null) ExceptionDispatchInfo.Capture(error).Throw();
    }
}
