// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Tumiki.Audio.Nodes;
using Tumiki.Audio.Session;
using Tumiki.Core.Graph;

namespace Tumiki.ViewModels;

public sealed partial class MidiChannelFilterSettingsViewModel : NodeSettingsViewModel
{
    public MidiChannelFilterSettingsViewModel(GraphSession session, NodeModel model, Action<Guid> onUpdated)
        : base(session, model, onUpdated)
    {
        var mask = NodeSettings.GetInt(Current, "channelMask", MidiChannelFilterNode.AllChannels);
        Channels = Enumerable.Range(1, 16)
            .Select(ch => new MidiChannelFilterChoice(ch, (mask & (1 << (ch - 1))) != 0, SaveChannels)).ToArray();
        Load(() => PassSystem = NodeSettings.GetBool(Current, "passSystem", true));
    }

    public IReadOnlyList<MidiChannelFilterChoice> Channels { get; }

    [ObservableProperty]
    public partial bool PassSystem { get; set; }

    partial void OnPassSystemChanged(bool value) => Commit(s => s["passSystem"] = value);

    void SaveChannels()
    {
        var mask = Channels.Aggregate(0, (bits, ch) => ch.IsSelected ? bits | (1 << (ch.Channel - 1)) : bits);
        Commit(s => s["channelMask"] = mask);
    }

    void SelectChannels(bool selected)
    {
        Load(() =>
        {
            foreach (var ch in Channels) ch.IsSelected = selected;
        });
        SaveChannels();
    }

    [RelayCommand]
    void SelectAll() => SelectChannels(true);

    [RelayCommand]
    void ClearAll() => SelectChannels(false);
}

public sealed partial class MidiChannelFilterChoice : ObservableObject
{
    readonly Action _onChanged;

    public MidiChannelFilterChoice(int channel, bool selected, Action onChanged)
    {
        Channel = channel;
        IsSelected = selected;
        _onChanged = onChanged;
    }

    public int Channel { get; }

    [ObservableProperty]
    public partial bool IsSelected { get; set; }

    partial void OnIsSelectedChanged(bool value) => _onChanged?.Invoke();
}
