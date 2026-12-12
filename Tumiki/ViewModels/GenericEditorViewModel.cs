// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows.Data;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Tumiki.Plugins;
using Tumiki.Plugins.Control;
using Tumiki.Resources;

namespace Tumiki.ViewModels;

/// <summary>
/// 汎用エディタ (パラメータの一覧をスライダーで操作する窓) の中身。プラグインの画面を使わないので、
/// エディタを持たないプラグイン (BitShiftGain など) でも、別プロセス (ブリッジ) のプラグインでも、同じように操作できる。
/// </summary>
public sealed partial class GenericEditorViewModel : ObservableObject
{
    readonly IPluginNode _node;
    bool _syncingProgram;

    public GenericEditorViewModel(IPluginNode node)
    {
        _node = node;
        ParameterView = CollectionViewSource.GetDefaultView(ParameterRows);
        ParameterView.Filter = o => Filter.Length == 0 || (o is ParameterRow row && row.Name.Contains(Filter, StringComparison.CurrentCultureIgnoreCase));

        // プログラム (内蔵プリセット) が 2 個以上あるときだけ、選択欄を出す (エディタ窓の選択欄と同じ)
        try { ProgramNames = node.GetProgramNames(); }
        catch { ProgramNames = []; }
        Update();
    }

    public IPluginNode Node => _node;

    public string Title => string.Format(Strings.GenericEditor_TitleFormat, _node.Name, _node.Format);

    // ---- パラメータ ----

    public ObservableCollection<ParameterRow> ParameterRows { get; } = [];

    /// <summary>名前で絞り込んだ一覧。</summary>
    public ICollectionView ParameterView { get; }

    [ObservableProperty]
    public partial string Filter { get; set; } = "";

    partial void OnFilterChanged(string value) => ParameterView.Refresh();

    [ObservableProperty]
    public partial string Status { get; set; } = "";

    /// <summary>プラグインの今の値を読み直す (プラグイン側・MIDI ラーン・プログラムの切り替えでの変化を映す)。</summary>
    public void Update()
    {
        if (!_node.IsLoaded)
        {
            Status = _node.Error is { } error ? string.Format(Strings.Common_CannotLoad, error) : Strings.Common_PluginNotLoaded;
            return;
        }

        IReadOnlyList<ParameterValue> values;
        try
        {
            values = _node.GetParameterValues();
        }
        catch (Exception ex)
        {
            // ブリッジが落ちたときなど。窓は閉じずに、理由を出して待つ (再起動すれば、また読める)
            Status = string.Format(Strings.Settings_Parameters_ReadFailed, ex.Message);
            return;
        }
        ParameterRow.Sync(ParameterRows, values, SendParameter);
        Status = values.Count == 0 ? Strings.Settings_Parameters_None : string.Format(Strings.GenericEditor_ParameterCount, values.Count);
        SyncProgram();
    }

    void SendParameter(string key, double value)
    {
        try
        {
            _node.SetParameterValue(key, value);
        }
        catch (Exception ex)
        {
            Status = string.Format(Strings.Settings_Parameters_SetFailed, ex.Message);
        }
    }

    // ---- プログラムの選択欄 ----

    public IReadOnlyList<string> ProgramNames { get; }

    public bool HasPrograms => ProgramNames.Count >= 2;

    [ObservableProperty]
    public partial int SelectedProgram { get; set; } = -1;

    partial void OnSelectedProgramChanged(int value)
    {
        if (_syncingProgram || value < 0) return;
        try
        {
            _node.SelectProgram(value);
            // 切り替えでパラメータの値が変わるので、すぐに読み直す
            Update();
        }
        catch (Exception ex)
        {
            Status = string.Format(Strings.GenericEditor_ProgramFailed, ex.Message);
        }
    }

    [RelayCommand]
    void PreviousProgram() => StepProgram(-1);

    [RelayCommand]
    void NextProgram() => StepProgram(1);

    void StepProgram(int delta)
    {
        if (!HasPrograms) return;
        SelectedProgram = Math.Clamp(Math.Max(0, SelectedProgram) + delta, 0, ProgramNames.Count - 1);
    }

    /// <summary>プラグインが今選んでいるプログラムに、選択欄を合わせる。</summary>
    void SyncProgram()
    {
        if (!HasPrograms) return;
        int current;
        try { current = _node.CurrentProgram(0); }
        catch { return; }
        if (current < 0 || current >= ProgramNames.Count || current == SelectedProgram) return;
        _syncingProgram = true;
        try { SelectedProgram = current; }
        finally { _syncingProgram = false; }
    }
}
