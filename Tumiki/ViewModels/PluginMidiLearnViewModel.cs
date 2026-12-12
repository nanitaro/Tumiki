// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Collections.ObjectModel;
using System.Text.Json.Nodes;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Tumiki.Plugins;
using Tumiki.Plugins.Control;
using Tumiki.Resources;

namespace Tumiki.ViewModels;

/// <summary>MIDI ラーンの開始・受信・解除と、割り当ての設定。</summary>
public sealed partial class PluginMidiLearnViewModel : PluginSettingsSectionViewModel
{
    List<MidiLearnBinding> _bindings;

    public PluginMidiLearnViewModel(IPluginNode node, Func<JsonObject> current,
        Action<Action<JsonObject>> commit, Action<string> report)
        : base(node, current, commit, report)
    {
        _bindings = MidiLearnMap.Read(Current);
        Parameters = node.GetParameters();
        SyncLists();
    }

    // ---- MIDI ラーン ----

    public IReadOnlyList<PluginParameterInfo> Parameters { get; }

    public ObservableCollection<MidiLearnBinding> Bindings { get; } = [];

    [ObservableProperty]
    public partial PluginParameterInfo? SelectedParameter { get; set; }

    [ObservableProperty]
    public partial bool IsLearning { get; set; }

    [RelayCommand]
    void StartLearn()
    {
        if (SelectedParameter == null)
        {
            Message = Strings.Settings_MidiLearn_SelectParameter;
            return;
        }
        _node.ControlSurface.BeginLearn(SelectedParameter.Key);
        IsLearning = true;
        Message = string.Format(Strings.Settings_MidiLearn_MoveCc, SelectedParameter.Name);
    }

    [RelayCommand]
    void CancelLearn()
    {
        _node.ControlSurface.CancelLearn();
        IsLearning = false;
        Message = "";
    }

    void PollLearn()
    {
        if (!IsLearning || SelectedParameter is not { } parameter) return;
        if (!_node.ControlSurface.TryTakeLearned(out var channel, out var controller)) return;
        IsLearning = false;
        var binding = new MidiLearnBinding(channel + 1, controller, parameter.Key, parameter.Name);
        _bindings = [.. _bindings.Where(b => (b.Channel, b.Controller) != (binding.Channel, binding.Controller)), binding];
        Commit(s => MidiLearnMap.Write(s, _bindings));
        SyncLists();
        Message = string.Format(Strings.Settings_MidiLearn_Assigned, binding.Label);
    }

    [RelayCommand]
    void RemoveBinding(MidiLearnBinding? binding)
    {
        if (binding == null) return;
        _bindings = [.. _bindings.Where(b => b != binding)];
        Commit(s => MidiLearnMap.Write(s, _bindings));
        SyncLists();
    }

    void SyncLists()
    {
        Bindings.Clear();
        foreach (var binding in _bindings) Bindings.Add(binding);
    }

    public override void Refresh()
    {
        base.Refresh();
        PollLearn();
    }
}
