// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Text.Json.Nodes;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Tumiki.Audio.Nodes;
using Tumiki.Audio.Session;
using Tumiki.Core.Graph;
using Tumiki.Resources;

namespace Tumiki.ViewModels;

public sealed partial class SoundFontSettingsViewModel : NodeSettingsViewModel
{
    readonly GraphSession _session;
    public SoundFontSettingsViewModel(GraphSession session, NodeModel model, Action<Guid> onUpdated) : base(session, model, onUpdated)
    {
        _session = session;
        Load(() =>
        {
            Path = Current["path"]?.GetValue<string>() ?? "";
            GainDb = NodeSettings.GetDouble(Current, "gainDb", 0);
            MaxVoices = Math.Clamp(NodeSettings.GetInt(Current, "maxVoices", 64), 1, 1024);
            RootKey = Math.Clamp(NodeSettings.GetInt(Current, "rootKey", 60), 0, 127);
            DrumChannel = Math.Clamp(NodeSettings.GetInt(Current, "percussionChannel", 9) + 1, 0, 16);
            GsXgDrums = NodeSettings.GetBool(Current, "gsXgDrums", true);
        });
        var channels = Current["channels"] as JsonArray;
        Channels = Enumerable.Range(0, 16).Select(ch =>
        {
            var setting = channels != null && ch < channels.Count ? channels[ch] as JsonObject : null;
            return new SoundFontChannelViewModel(ch + 1,
                setting == null ? 0 : NodeSettings.GetInt(setting, "bank", 0),
                setting == null ? 0 : NodeSettings.GetInt(setting, "program", 0), CommitChannels);
        }).ToArray();
        Refresh();
    }

    public IReadOnlyList<SoundFontChannelViewModel> Channels { get; }
    public static IReadOnlyList<string> DrumChannelChoices { get; } = [Strings.Settings_SoundFont_DrumDisabled, .. Enumerable.Range(1, 16).Select(channel => channel.ToString())];
    public bool IsSf2 => System.IO.Path.GetExtension(Path.Trim().Trim('"')).Equals(".sf2", StringComparison.OrdinalIgnoreCase);
    public bool IsWave => System.IO.Path.GetExtension(Path.Trim().Trim('"')).Equals(".wav", StringComparison.OrdinalIgnoreCase);

    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsSf2)), NotifyPropertyChangedFor(nameof(IsWave))]
    public partial string Path { get; set; } = "";
    [ObservableProperty] public partial double GainDb { get; set; }
    [ObservableProperty] public partial int MaxVoices { get; set; }
    [ObservableProperty] public partial int RootKey { get; set; }
    [ObservableProperty] public partial int DrumChannel { get; set; }
    [ObservableProperty] public partial bool GsXgDrums { get; set; }
    [ObservableProperty] public partial string Status { get; set; } = "";
    [ObservableProperty] public partial string VoiceCountText { get; set; } = string.Format(Strings.Settings_SoundFont_VoiceCount, 0, 64);
    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(OpenCatalogCommand))]
    public partial bool HasCatalog { get; set; }
    [ObservableProperty] public partial string CatalogInfo { get; set; } = "";
    [ObservableProperty] public partial string CatalogButtonText { get; set; } = "";

    partial void OnPathChanged(string value) { Commit(s => ProjectOpenCheck.SetPath(s, value.Trim().Trim('"'))); Refresh(); }
    partial void OnGainDbChanged(double value) => Commit(s => s["gainDb"] = Math.Round(value, 1));
    partial void OnMaxVoicesChanged(int value) => Commit(s => s["maxVoices"] = Math.Clamp(value, 1, 1024));
    partial void OnRootKeyChanged(int value) => Commit(s => s["rootKey"] = Math.Clamp(value, 0, 127));
    partial void OnDrumChannelChanged(int value) => Commit(s => s["percussionChannel"] = Math.Clamp(value, 0, 16) - 1);
    partial void OnGsXgDrumsChanged(bool value) => Commit(s => s["gsXgDrums"] = value);

    void CommitChannels() => Commit(s => s["channels"] = new JsonArray(Channels.Select(ch =>
        (JsonNode)new JsonObject { ["bank"] = ch.Bank, ["program"] = ch.Program }).ToArray()));

    [RelayCommand]
    void Browse()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog { ClientGuid = FileDialogClientGuids.SoundFontBrowse, Filter = $"{Strings.Settings_SoundFont_Filter}|*.sf2;*.sfz;*.wav|SoundFont 2|*.sf2|SFZ|*.sfz|WAV|*.wav|{Strings.Common_AllFilesFilter}|*.*" };
        if (dialog.ShowDialog() != true) return;
        // 同じファイルを選び直したときも、「安全に開く」で付けた読まない印を消す (値が変わらないと OnPathChanged が呼ばれないため)
        if (Path == dialog.FileName) { Commit(s => ProjectOpenCheck.SetPath(s, Path)); Refresh(); }
        else Path = dialog.FileName;
    }

    [RelayCommand]
    void Reload() => _session.UpdateNodeSettings(Model.Id, (JsonObject)Current.DeepClone(), forceReload: true);

    [RelayCommand(CanExecute = nameof(HasCatalog))]
    void OpenCatalog() => Views.SoundFontCatalogWindow.ShowFor(_session, Model.Id);

    public bool CanInitialize => _session.GetNode(Model.Id) is SoundFontNode { Error: null } &&
        !string.IsNullOrWhiteSpace(Current["path"]?.GetValue<string>());

    [RelayCommand(CanExecute = nameof(CanInitialize))]
    void Initialize()
    {
        if (_session.GetNode(Model.Id) is SoundFontNode node) node.Initialize(_session.IsRunning);
    }

    public override void Refresh()
    {
        OnPropertyChanged(nameof(CanInitialize));
        InitializeCommand.NotifyCanExecuteChanged();
        var loaded = _session.GetNode(Model.Id) as SoundFontNode;
        VoiceCountText = string.Format(Strings.Settings_SoundFont_VoiceCount, loaded?.ActiveVoiceCount ?? 0, Math.Clamp(MaxVoices, 1, 1024));
        HasCatalog = loaded?.HasCatalog == true;
        CatalogInfo = HasCatalog ? loaded!.FileInfo : "";
        CatalogButtonText = loaded?.CatalogKind == SoundFontCatalogKind.Presets ? Strings.Settings_SoundFont_PresetList : Strings.Settings_SoundFont_CatalogList;
        Status = _session.GetNode(Model.Id) switch
        {
            SoundFontNode { SizeLimitExceeded: true } => SoundFontNode.SizeLimitMessage,
            SoundFontNode node => node.Error != null ? string.Format(Strings.Settings_SoundFont_LoadFailed, node.Error) :
                HasCatalog ? node.Warning ?? "" : node.FileInfo,
            PendingNode pending => pending.Error == null ? Strings.Settings_SoundFont_Loading : string.Format(Strings.Settings_SoundFont_LoadFailed, pending.Error),
            _ => "",
        };
    }
}

public sealed class SoundFontChannelViewModel(int channel, int bank, int program, Action changed) : ObservableObject
{
    int _bank = Math.Clamp(bank, 0, 127), _program = Math.Clamp(program, 0, 127);
    public int Channel => channel;
    public int Bank { get => _bank; set { if (SetProperty(ref _bank, Math.Clamp(value, 0, 127))) changed(); } }
    public int Program { get => _program; set { if (SetProperty(ref _program, Math.Clamp(value, 0, 127))) changed(); } }
}
