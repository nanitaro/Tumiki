// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using CommunityToolkit.Mvvm.ComponentModel;
using Tumiki.Audio.Nodes;
using Tumiki.Audio.Session;
using Tumiki.Core.Graph;
using Tumiki.Resources;

namespace Tumiki.ViewModels;

public sealed partial class FilePlayerSettingsViewModel : NodeSettingsViewModel
{
    readonly GraphSession _session;

    [ObservableProperty]
    public partial string FileInfo { get; set; } = "";

    public FilePlayerSettingsViewModel(GraphSession session, NodeModel model, Action<Guid> onUpdated) : base(session, model, onUpdated)
    {
        _session = session;
        Load(() =>
        {
            Path = Current["path"]?.GetValue<string>() ?? "";
            Loop = Current["loop"]?.GetValue<bool>() ?? false;
            FollowTransport = Current["followTransport"]?.GetValue<bool>() ?? true;
            GainDb = NodeSettings.GetDouble(Current, "gainDb", 0);
        });
        Refresh();
    }

    [ObservableProperty]
    public partial string Path { get; set; } = "";

    [ObservableProperty]
    public partial bool Loop { get; set; }

    /// <summary>「トランスポート再生中だけ流す」。外すと「エンジン動作中は流す」。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PlayAlways))]
    public partial bool FollowTransport { get; set; }

    /// <summary>「エンジン動作中は流す」。<see cref="FollowTransport"/> の裏側 (ラジオの 2 つ目に結ぶ)。</summary>
    public bool PlayAlways
    {
        get => !FollowTransport;
        set => FollowTransport = !value;
    }

    [ObservableProperty]
    public partial double GainDb { get; set; }

    [ObservableProperty]
    public partial string Status { get; set; } = "";

    partial void OnPathChanged(string value)
    {
        Commit(s => ProjectOpenCheck.SetPath(s, value.Trim().Trim('"')));
        Refresh();
    }

    partial void OnLoopChanged(bool value) => Commit(s => s["loop"] = value);

    partial void OnFollowTransportChanged(bool value) => Commit(s => s["followTransport"] = value);

    partial void OnGainDbChanged(double value) => Commit(s => s["gainDb"] = Math.Round(value, 1));

    [CommunityToolkit.Mvvm.Input.RelayCommand]
    void Browse()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog { ClientGuid = FileDialogClientGuids.FilePlayerBrowse, Filter = $"{Strings.Settings_FilePlayer_Filter}|*.wav;*.wave;*.mp3;*.aac;*.m4a;*.wma;*.flac;*.aiff;*.aif;*.ogg;*.oga;*.opus;*.caf;*.w64;*.au;*.snd|{Strings.Common_AllFilesFilter}|*.*" };
        if (dialog.ShowDialog() != true) return;
        // 同じファイルを選び直したときも、「安全に開く」で付けた読まない印を消す (値が変わらないと OnPathChanged が呼ばれないため)
        if (Path == dialog.FileName) Commit(s => ProjectOpenCheck.SetPath(s, Path));
        else Path = dialog.FileName;
    }

    public override void Refresh()
    {
        // ファイル変更で本体が置き換わるため、保持した参照ではなく現在の本体から読む。
        var node = _session.GetNode(Model.Id) as FilePlayerNode;
        Status = node?.Status ?? "";
        FileInfo = node?.FileInfo ?? "";
    }
}

public sealed partial class MidiFilePlayerSettingsViewModel : NodeSettingsViewModel
{
    readonly GraphSession _session;

    public MidiFilePlayerSettingsViewModel(GraphSession session, NodeModel model, Action<Guid> onUpdated) : base(session, model, onUpdated)
    {
        _session = session;
        Load(() =>
        {
            Path = Current["path"]?.GetValue<string>() ?? "";
            Loop = Current["loop"]?.GetValue<bool>() ?? false;
            FollowTransport = Current["followTransport"]?.GetValue<bool>() ?? true;
            ApplyTempo = Current["applyTempo"]?.GetValue<bool>() ?? false;
        });
        Refresh();
    }

    [ObservableProperty]
    public partial string Path { get; set; } = "";

    [ObservableProperty]
    public partial bool Loop { get; set; }

    /// <summary>「トランスポート再生中だけ流す」。外すと「エンジン動作中は流す」。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PlayAlways))]
    public partial bool FollowTransport { get; set; }

    /// <summary>「エンジン動作中は流す」。<see cref="FollowTransport"/> の裏側 (ラジオの 2 つ目に結ぶ)。</summary>
    public bool PlayAlways
    {
        get => !FollowTransport;
        set => FollowTransport = !value;
    }

    /// <summary>画面のテンポを、ファイルのテンポに合わせる (グラフに 1 つまで。あとから選んだノードが優先)。</summary>
    [ObservableProperty]
    public partial bool ApplyTempo { get; set; }

    [ObservableProperty]
    public partial string Status { get; set; } = "";

    partial void OnPathChanged(string value)
    {
        Commit(s => ProjectOpenCheck.SetPath(s, value.Trim().Trim('"')));
        Refresh();
    }

    partial void OnLoopChanged(bool value) => Commit(s => s["loop"] = value);

    partial void OnFollowTransportChanged(bool value) => Commit(s => s["followTransport"] = value);

    partial void OnApplyTempoChanged(bool value)
    {
        if (IsLoading) return;
        if (!value)
        {
            Commit(s => s["applyTempo"] = false);
            return;
        }
        // 反映するノードは 1 つだけ。ほかのノードのチェックは外れる (設定欄を読み直させる)
        foreach (var id in _session.SetMidiTempoSource(Model.Id)) NotifyUpdated(id);
        NotifyUpdated(Model.Id);
    }

    [CommunityToolkit.Mvvm.Input.RelayCommand]
    void Browse()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog { ClientGuid = FileDialogClientGuids.MidiFilePlayerBrowse, Filter = $"{Strings.Settings_MidiFile_Filter}|*.mid;*.midi;*.smf;*.kar|{Strings.Common_AllFilesFilter}|*.*" };
        if (dialog.ShowDialog() != true) return;
        // 同じファイルを選び直したときも、「安全に開く」で付けた読まない印を消す (値が変わらないと OnPathChanged が呼ばれないため)
        if (Path == dialog.FileName) Commit(s => ProjectOpenCheck.SetPath(s, Path));
        else Path = dialog.FileName;
    }

    public override void Refresh() => Status = (_session.GetNode(Model.Id) as MidiFilePlayerNode)?.Status ?? "";
}
