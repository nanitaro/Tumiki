// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Text.Json.Nodes;
using CommunityToolkit.Mvvm.ComponentModel;
using Tumiki.Audio.Nodes;
using Tumiki.Audio.Session;
using Tumiki.Core.Graph;
using Tumiki.Resources;

namespace Tumiki.ViewModels;

public sealed partial class MidiFileRecorderSettingsViewModel : RecordingSettingsViewModel
{
    readonly GraphSession _session;

    public MidiFileRecorderSettingsViewModel(GraphSession session, NodeModel model, Action<Guid> onUpdated) : base(session, model, onUpdated)
    {
        _session = session;
        Load(() =>
        {
            Path = Current["path"]?.GetValue<string>() ?? "";
            LoadRecordingTrigger();
            var resolution = Current["ticksPerQuarter"] is JsonValue v && v.TryGetValue<int>(out var whole) ? whole : MidiFileRecorderNode.DefaultResolution;
            SelectedResolution = Resolutions.First(r => r.Api == MidiFileRecorderNode.NormalizeResolution(resolution));
        });
        Refresh();
    }

    public IReadOnlyList<ApiItem<int>> Resolutions { get; } =
        [.. MidiFileRecorderNode.Resolutions.Select(r => new ApiItem<int>(r, r == MidiFileRecorderNode.DefaultResolution ? string.Format(Strings.Settings_MidiFileRecorder_DefaultResolution, r) : r.ToString()))];

    [ObservableProperty]
    public partial ApiItem<int> SelectedResolution { get; set; } = null!;

    [ObservableProperty]
    public partial string Path { get; set; } = "";

    [ObservableProperty]
    public partial string Status { get; set; } = "";

    partial void OnPathChanged(string value) => Commit(s => ProjectOpenCheck.SetPath(s, value.Trim().Trim('"')));

    partial void OnSelectedResolutionChanged(ApiItem<int> value)
    {
        if (value != null) Commit(s => s["ticksPerQuarter"] = value.Api);
    }

    protected override void OnRecordingTriggerCommitted() => Refresh();

    [CommunityToolkit.Mvvm.Input.RelayCommand]
    void Browse()
    {
        var dialog = new Microsoft.Win32.SaveFileDialog { ClientGuid = FileDialogClientGuids.MidiFileRecorderBrowse, Filter = $"{Strings.Settings_MidiFile_Filter}|*.mid|{Strings.Common_AllFilesFilter}|*.*", DefaultExt = ".mid", OverwritePrompt = false };
        if (dialog.ShowDialog() != true) return;
        // 同じファイルを選び直したときも、「安全に開く」で付けた読まない印を消す (値が変わらないと OnPathChanged が呼ばれないため)
        if (Path == dialog.FileName) Commit(s => ProjectOpenCheck.SetPath(s, Path));
        else Path = dialog.FileName;
    }

    /// <summary>実際に録っているか (状態の文字を赤くする)。</summary>
    [ObservableProperty]
    public partial bool IsRecordingNow { get; set; }

    public override void Refresh()
    {
        var node = _session.GetNode(Model.Id) as MidiFileRecorderNode;
        Status = node?.Status ?? "";
        IsRecordingNow = node?.IsRecordingNow ?? false;
    }
}
