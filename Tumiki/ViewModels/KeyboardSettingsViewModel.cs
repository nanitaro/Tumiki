// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using CommunityToolkit.Mvvm.ComponentModel;
using Tumiki.Audio.Nodes;
using Tumiki.Audio.Session;
using Tumiki.Core.Graph;

namespace Tumiki.ViewModels;

/// <summary>画面の鍵盤の設定欄。鍵盤の部品 (KeyboardView) から NoteOn / NoteOff を受けて、ノードへ MIDI を送る。</summary>
public sealed partial class KeyboardSettingsViewModel : NodeSettingsViewModel
{
    readonly GraphSession _session;
    readonly HashSet<int> _sounding = [];
    int _soundingChannel;

    public KeyboardSettingsViewModel(GraphSession session, NodeModel model, Action<Guid> onUpdated) : base(session, model, onUpdated)
    {
        _session = session;
        Load(() =>
        {
            Channel = Math.Clamp(NodeSettings.GetInt(Current, "channel", 1), 1, 16);
            Velocity = Math.Clamp(NodeSettings.GetInt(Current, "velocity", 100), 1, 127);
            Octave = Math.Clamp(NodeSettings.GetInt(Current, "octave", 4), MinOctave, MaxOctave);
        });
    }

    /// <summary>鍵盤の左端のオクターブ (C4 = 60 の「4」)。2 オクターブ出すので、上は 8 まで。</summary>
    public const int MinOctave = -1, MaxOctave = 8;

    public IReadOnlyList<int> Channels { get; } = [.. Enumerable.Range(1, 16)];

    [ObservableProperty]
    public partial int Channel { get; set; }

    [ObservableProperty]
    public partial int Velocity { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(OctaveText))]
    [NotifyPropertyChangedFor(nameof(BaseNote))]
    public partial int Octave { get; set; }

    /// <summary>鍵盤の左端の音 (C)。</summary>
    public int BaseNote => (Octave + 1) * 12;

    public string OctaveText => $"C{Octave} 〜 B{Octave + 1}";

    /// <summary>鳴らしている音が変わった (鍵盤の部品が描き直すため)。</summary>
    public event EventHandler? SoundingChanged;

    partial void OnChannelChanged(int value)
    {
        // 前のチャンネルで鳴っている音を、先に止める
        AllNotesOff();
        Commit(s => s["channel"] = value);
    }

    partial void OnVelocityChanged(int value) => Commit(s => s["velocity"] = value);

    partial void OnOctaveChanged(int value) => Commit(s => s["octave"] = value);

    [CommunityToolkit.Mvvm.Input.RelayCommand]
    void OctaveDown() => Octave = Math.Max(MinOctave, Octave - 1);

    [CommunityToolkit.Mvvm.Input.RelayCommand]
    void OctaveUp() => Octave = Math.Min(MaxOctave, Octave + 1);

    public bool IsSounding(int note) => _sounding.Contains(note);

    public void NoteOn(int note)
    {
        if (note is < 0 or > 127 || !_sounding.Add(note)) return;
        _soundingChannel = Channel;
        Send(0x90, note, Velocity);
    }

    public void NoteOff(int note)
    {
        if (!_sounding.Remove(note)) return;
        Send(0x80, note, 0);
    }

    /// <summary>鳴らしている音をすべて止める (窓からフォーカスが外れたとき、チャンネルを変えたとき)。</summary>
    public void AllNotesOff()
    {
        foreach (var note in _sounding.ToList()) NoteOff(note);
    }

    void Send(int command, int note, int velocity)
    {
        // ノードは作り直されることがあるので、そのつど探す
        if (_session.GetNode(Model.Id) is KeyboardNode node)
        {
            node.Channel = Channel;
            // ノートオフは、ノートオンを送ったときのチャンネルで送る (途中でチャンネルを変えても止まるように)
            var channel = (command == 0x80 ? _soundingChannel : Channel) - 1;
            node.Send((byte)(command | channel), (byte)note, (byte)velocity);
        }
        SoundingChanged?.Invoke(this, EventArgs.Empty);
    }
}
