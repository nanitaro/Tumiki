// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.IO;
using System.Text.Json.Nodes;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;
using Tumiki.Plugins;
using Tumiki.Resources;

namespace Tumiki.ViewModels;

/// <summary>プラグイン形式のプリセットと、名前を付けたユーザープリセットの操作。</summary>
public sealed partial class PluginPresetSettingsViewModel : PluginSettingsSectionViewModel
{
    readonly UserPresetStore? _presets;
    readonly Action _refresh;

    public PluginPresetSettingsViewModel(IPluginNode node, Func<JsonObject> current,
        Action<Action<JsonObject>> commit, Action<string> report, UserPresetStore? presets, Action refresh)
        : base(node, current, commit, report)
    {
        _presets = presets;
        _refresh = refresh;
        RefreshUserPresets();
    }

    [RelayCommand]
    void SavePreset()
    {
        var dialog = new SaveFileDialog
        {
            ClientGuid = FileDialogClientGuids.PresetSave(_node.Format),
            Filter = _node.PresetFilter, DefaultExt = _node.PresetExtension, FileName = _node.Name,
        };
        if (dialog.ShowDialog() != true) return;
        try
        {
            _node.SavePreset(dialog.FileName);
            Message = string.Format(Strings.Common_SavedFile, Path.GetFileName(dialog.FileName));
        }
        catch (Exception ex)
        {
            Message = string.Format(Strings.Common_SaveFailed, ex.Message);
        }
    }

    [RelayCommand]
    void LoadPreset()
    {
        var dialog = new OpenFileDialog
        {
            ClientGuid = FileDialogClientGuids.PresetLoad(_node.Format),
            Filter = _node.PresetFilter,
        };
        if (dialog.ShowDialog() != true) return;
        try
        {
            _node.LoadPreset(dialog.FileName);
            Message = string.Format(Strings.Common_LoadedFile, Path.GetFileName(dialog.FileName));
        }
        catch (Exception ex)
        {
            Message = string.Format(Strings.Common_LoadFailed, ex.Message);
        }
        _refresh();
    }

    // ---- ユーザープリセット (名前を付けて保存して、一覧から呼び出す) ----

    /// <summary>保存してあるユーザープリセットの名前 (このプラグインの分)。</summary>
    [ObservableProperty]
    public partial IReadOnlyList<string> UserPresetNames { get; set; } = [];

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(LoadUserPresetCommand))]
    [NotifyCanExecuteChangedFor(nameof(DeleteUserPresetCommand))]
    public partial string? SelectedUserPreset { get; set; }

    public bool HasUserPresetStore => _presets != null;

    bool HasSelectedUserPreset() => SelectedUserPreset != null;

    /// <summary>一覧を、保存してあるプリセットから読み直す。選んでいたものは、残っていれば選び直す。</summary>
    void RefreshUserPresets(string? select = null)
    {
        if (_presets == null) return;
        var previous = select ?? SelectedUserPreset;
        UserPresetNames = _presets.List(PresetSource.Of(_node));
        SelectedUserPreset = UserPresetNames.FirstOrDefault(n => string.Equals(n, previous, StringComparison.CurrentCultureIgnoreCase));
    }

    [RelayCommand]
    void SaveUserPreset()
    {
        if (_presets == null) return;
        var source = PresetSource.Of(_node);
        var name = Views.TextPromptWindow.Ask(Strings.Settings_Preset_SaveUserTitle, Strings.Settings_Preset_SaveUserPrompt, SelectedUserPreset ?? "");
        if (name == null) return;
        name = name.Trim();
        if (UserPresetStore.SafeName(name).Length == 0)
        {
            Message = Strings.Settings_Preset_NameRequired;
            return;
        }
        if (_presets.Exists(source, name) &&
            System.Windows.MessageBox.Show(string.Format(Strings.Settings_Preset_OverwriteConfirm, name), Strings.Settings_Preset_UserPresets,
                System.Windows.MessageBoxButton.YesNo, System.Windows.MessageBoxImage.Question) != System.Windows.MessageBoxResult.Yes) return;
        try
        {
            _presets.Save(source, name);
            RefreshUserPresets(UserPresetStore.SafeName(name));
            Message = string.Format(Strings.Settings_Preset_UserSaved, name);
        }
        catch (Exception ex)
        {
            Message = string.Format(Strings.Common_SaveFailed, ex.Message);
        }
    }

    [RelayCommand(CanExecute = nameof(HasSelectedUserPreset))]
    void LoadUserPreset()
    {
        if (_presets == null || SelectedUserPreset is not { } name) return;
        try
        {
            _presets.Load(PresetSource.Of(_node), name);
            Message = string.Format(Strings.Settings_Preset_UserLoaded, name);
        }
        catch (Exception ex)
        {
            Message = string.Format(Strings.Common_LoadFailed, ex.Message);
        }
        _refresh();
    }

    [RelayCommand(CanExecute = nameof(HasSelectedUserPreset))]
    void DeleteUserPreset()
    {
        if (_presets == null || SelectedUserPreset is not { } name) return;
        if (System.Windows.MessageBox.Show(string.Format(Strings.Settings_Preset_DeleteConfirm, name), Strings.Settings_Preset_UserPresets,
                System.Windows.MessageBoxButton.YesNo, System.Windows.MessageBoxImage.Question) != System.Windows.MessageBoxResult.Yes) return;
        try
        {
            _presets.Delete(PresetSource.Of(_node), name);
            RefreshUserPresets();
            Message = string.Format(Strings.Settings_Preset_UserDeleted, name);
        }
        catch (Exception ex)
        {
            Message = string.Format(Strings.Common_DeleteFailed, ex.Message);
        }
    }

}
