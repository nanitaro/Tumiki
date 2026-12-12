// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Collections.ObjectModel;
using System.IO;
using System.Text.Json.Nodes;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;
using Tumiki.Plugins;
using Tumiki.Plugins.Control;
using Tumiki.Resources;

namespace Tumiki.ViewModels;

/// <summary>プログラムチェンジの方法・バンク・マップと、チャンネルごとの状態表示。</summary>
public sealed partial class PluginProgramSettingsViewModel : PluginSettingsSectionViewModel
{
    ProgramChangeSettings _programChange;

    public PluginProgramSettingsViewModel(IPluginNode node, Func<JsonObject> current,
        Action<Action<JsonObject>> commit, Action<string> report)
        : base(node, current, commit, report)
    {
        _programChange = ProgramChangeSettings.From(Current);
        // CLAP と LV2 にはプログラム用パラメータがないので、その方法は出さない (保存されていた値なら、選んだまま見せる)。
        // CLAP のプリセット (preset-discovery) と LV2 のプリセットは、VST2 の effSetProgram と同じ方式で選ぶ。
        // DirectX プラグインにはプログラムがないので、パラメータの方法も effSetProgram の方法も出さない
        var clap = node.Format == "CLAP";
        var lv2 = node.Format == "LV2";
        var dx = node.Format == "DX";
        ApiItem<ProgramChangeMode>[] modes =
        [
            new(ProgramChangeMode.Auto, Strings.Settings_Program_ModeAuto),
            new(ProgramChangeMode.Parameter, Strings.Settings_Program_ModeParameter),
            new(ProgramChangeMode.SetProgram, clap ? Strings.Settings_Program_ModeClapPreset : lv2 ? Strings.Settings_Program_ModeLv2Preset : "effSetProgram (VST2)"),
            new(ProgramChangeMode.Passthrough, Strings.Settings_Program_ModePassthrough),
            new(ProgramChangeMode.Map, Strings.Settings_Program_ModeMap),
            new(ProgramChangeMode.Ignore, Strings.Settings_Program_ModeIgnore),
        ];
        Modes = [.. modes.Where(m => m.Api == _programChange.Mode
            || (m.Api != ProgramChangeMode.Parameter || !(clap || lv2 || dx)) && (m.Api != ProgramChangeMode.SetProgram || !dx))];
        BankModes =
        [
            new(BankMode.Auto, Strings.Common_Auto),
            new(BankMode.None, Strings.Settings_Program_BankNone),
            new(BankMode.Msb, Strings.Settings_Program_BankMsb),
            new(BankMode.Lsb, Strings.Settings_Program_BankLsb),
            new(BankMode.MsbLsb, Strings.Settings_Program_BankMsbLsb),
        ];
        Channels = [.. Enumerable.Range(1, 16).Select(c => new ChannelProgramRow(c))];
        Load(() =>
        {
            SelectedMode = Modes.First(m => m.Api == _programChange.Mode);
            SelectedBankMode = BankModes.First(m => m.Api == _programChange.BankMode);
            AllNotesOff = _programChange.AllNotesOff;
        });
        SyncLists();
    }

    // ---- プログラムチェンジ ----

    public IReadOnlyList<ApiItem<ProgramChangeMode>> Modes { get; }

    public IReadOnlyList<ApiItem<BankMode>> BankModes { get; }

    public ObservableCollection<ChannelProgramRow> Channels { get; }

    [ObservableProperty]
    public partial ApiItem<ProgramChangeMode>? SelectedMode { get; set; }

    [ObservableProperty]
    public partial ApiItem<BankMode>? SelectedBankMode { get; set; }

    [ObservableProperty]
    public partial bool AllNotesOff { get; set; }

    partial void OnSelectedModeChanged(ApiItem<ProgramChangeMode>? value) => CommitProgramChange(_programChange with { Mode = value?.Api ?? ProgramChangeMode.Auto });

    partial void OnSelectedBankModeChanged(ApiItem<BankMode>? value) => CommitProgramChange(_programChange with { BankMode = value?.Api ?? BankMode.Auto });

    partial void OnAllNotesOffChanged(bool value) => CommitProgramChange(_programChange with { AllNotesOff = value });

    void CommitProgramChange(ProgramChangeSettings settings)
    {
        _programChange = settings;
        Commit(s => settings.WriteTo(s));
    }

    /// <summary>チャンネルごとの、バンク・プログラム・名前・切り替えの方法を表示し直す。</summary>
    void RefreshChannels()
    {
        foreach (var s in _node.ControlSurface.Snapshot())
        {
            var row = Channels[s.Channel - 1];
            var channel = s.Channel - 1;
            var current = _node.CurrentProgram(channel);
            var name = current >= 0 ? _node.ProgramName(channel, current) : null;
            // 設定欄は幅が狭く、1 行に詰めると語の途中で折り返されて読みにくいので、意味の区切りごとに行を分ける
            var lines = new List<string> { $"ch{s.Channel}" };
            lines.Add(s.Program >= 0 ? string.Format(Strings.Settings_Program_Received, s.Msb, s.Lsb, s.Program) : Strings.Settings_Program_NotReceived);
            var result = s.OutOfRange ? Strings.Settings_Program_OutOfRange : s.LastAction switch
            {
                ProgramAction.SetParameter or ProgramAction.SetProgram => string.Format(Strings.Settings_Program_Selected, s.LastIndex),
                ProgramAction.LoadMapEntry => Strings.Settings_Program_LoadedMap,
                ProgramAction.Forward => Strings.Settings_Program_Forwarded,
                ProgramAction.Swallow => Strings.Settings_Program_Swallowed,
                _ => "",
            };
            var bank = s.BankHandledByPlugin ? Strings.Settings_Program_BankByPlugin : "";
            var resultLine = string.Join(" ", new[] { result, bank }.Where(t => t.Length > 0));
            if (resultLine.Length > 0) lines.Add($"  {resultLine}");
            if (current >= 0) lines.Add(name is { Length: > 0 } ? string.Format(Strings.Settings_Program_CurrentNamed, current, name) : string.Format(Strings.Settings_Program_Current, current));
            lines.Add(string.Format(Strings.Settings_Program_Source, _node.ProgramSource(channel)));
            row.Text = string.Join(Environment.NewLine, lines);
            row.IsVisible = s.Channel == 1 || s.Changes > 0;
        }
    }

    // ---- プログラムマップ ----

    public ObservableCollection<ProgramMapEntry> MapEntries { get; } = [];

    /// <summary>1〜16。0 はすべてのチャンネル。</summary>
    [ObservableProperty]
    public partial int MapChannel { get; set; }

    /// <summary>-1 はどれでも。</summary>
    [ObservableProperty]
    public partial int MapMsb { get; set; } = -1;

    [ObservableProperty]
    public partial int MapLsb { get; set; } = -1;

    /// <summary>MIDI のプログラム番号 (0〜127)。</summary>
    [ObservableProperty]
    public partial int MapProgram { get; set; }

    [ObservableProperty]
    public partial string MapLabel { get; set; } = "";

    ProgramMapEntry NewEntry(string? state, string? file, string fallbackLabel) => new()
    {
        Channel = Math.Clamp(MapChannel, 0, 16),
        Msb = Math.Clamp(MapMsb, -1, 127),
        Lsb = Math.Clamp(MapLsb, -1, 127),
        Program = Math.Clamp(MapProgram, 0, 127),
        Label = MapLabel.Trim().Length > 0 ? MapLabel.Trim() : fallbackLabel,
        State = state,
        File = file,
    };

    /// <summary>プラグインの今の状態を、指定の (チャンネル, バンク, プログラム) に割り当てる。</summary>
    [RelayCommand]
    void AddMapFromState()
    {
        if (_node.SaveState() is not { } state)
        {
            Message = Strings.Settings_Program_NoStateToSave;
            return;
        }
        AddMapEntry(NewEntry(Convert.ToBase64String(state), null, Strings.Settings_Program_CurrentState));
    }

    [RelayCommand]
    void AddMapFromFile()
    {
        var dialog = new OpenFileDialog
        {
            ClientGuid = FileDialogClientGuids.ProgramMapFile(_node.Format),
            Filter = _node.PresetFilter,
        };
        if (dialog.ShowDialog() != true) return;
        AddMapEntry(NewEntry(null, dialog.FileName, Path.GetFileNameWithoutExtension(dialog.FileName)));
    }

    void AddMapEntry(ProgramMapEntry entry)
    {
        // 同じ条件の行は置き換える
        var map = _programChange.Map.Where(e => (e.Channel, e.Msb, e.Lsb, e.Program) != (entry.Channel, entry.Msb, entry.Lsb, entry.Program)).Append(entry)
            .OrderBy(e => e.Channel).ThenBy(e => e.Msb).ThenBy(e => e.Lsb).ThenBy(e => e.Program).ToList();
        CommitProgramChange(_programChange with { Map = map });
        SyncLists();
        Message = string.Format(Strings.Settings_Program_MapAdded, DescribeEntry(entry));
    }

    [RelayCommand]
    void RemoveMapEntry(ProgramMapEntry? entry)
    {
        if (entry == null) return;
        CommitProgramChange(_programChange with { Map = _programChange.Map.Where(e => e != entry).ToList() });
        SyncLists();
    }

    public static string DescribeEntry(ProgramMapEntry e) =>
        string.Format(Strings.Settings_Program_MapEntry, e.Channel == 0 ? Strings.Settings_Program_MapAllChannels : $"ch{e.Channel}", e.Msb < 0 ? "*" : e.Msb, e.Lsb < 0 ? "*" : e.Lsb, e.Program, e.Label, e.State != null ? Strings.Settings_Program_MapEntryState : e.File != null ? Strings.Settings_Program_MapEntryFile : "");

    void SyncLists()
    {
        MapEntries.Clear();
        foreach (var entry in _programChange.Map) MapEntries.Add(entry);
    }

    public override void Refresh()
    {
        base.Refresh();
        RefreshChannels();
    }
}
