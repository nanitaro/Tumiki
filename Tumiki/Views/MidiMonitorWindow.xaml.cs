// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Diagnostics;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using Tumiki.Audio.Nodes;
using Tumiki.Audio.Session;
using Tumiki.ViewModels;
using Tumiki.Resources;

namespace Tumiki.Views;

public partial class MidiMonitorWindow : Window
{
    static readonly Dictionary<(GraphSession, Guid), MidiMonitorWindow> s_windows = [];
    readonly GraphSession _session;
    readonly Guid _nodeId;
    readonly MidiMonitorNode _node;
    readonly DispatcherTimer _timer = new(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(33) };
    MidiMonitorState _front = new(), _back = new();
    long _lastLogRefresh;
    long _lastSnapshotCount = -1, _lastStatusCount = -1;
    string? _lastStatusMode;
    bool _detailDirty = true;

    MidiMonitorWindow(GraphSession session, Guid nodeId, MidiMonitorNode node, MidiMonitorSettingsViewModel settings)
    {
        InitializeComponent();
        _session = session;
        _nodeId = nodeId;
        _node = node;
        DataContext = settings;
        var name = session.Graph.Nodes.FirstOrDefault(n => n.Id == nodeId)?.Name;
        Title = string.Format(Strings.MidiMonitor_TitleFormat, name ?? "16ch");
        Monitor.SelectedChannelChanged += RefreshDetail;
        _timer.Tick += OnTick;
        session.Changed += OnSessionChanged;
        Loaded += (_, _) => { RefreshFrame(); _timer.Start(); };
        Closed += OnClosed;
    }

    public static void ShowFor(GraphSession session, Guid nodeId, MidiMonitorSettingsViewModel settings)
    {
        if (session.GetNode(nodeId) is not MidiMonitorNode node) return;
        if (s_windows.TryGetValue((session, nodeId), out var existing))
        {
            existing.DataContext = settings;
            if (existing.WindowState == WindowState.Minimized) existing.WindowState = WindowState.Normal;
            existing.Activate();
            return;
        }
        var window = new MidiMonitorWindow(session, nodeId, node, settings) { Owner = Application.Current.MainWindow };
        s_windows[(session, nodeId)] = window;
        window.Show();
    }

    void OnTick(object? sender, EventArgs e)
    {
        if (!ReferenceEquals(_session.GetNode(_nodeId), _node)) { Close(); return; }
        if (!IsVisible || WindowState == WindowState.Minimized) return;
        RefreshFrame();
    }

    void RefreshFrame()
    {
        var total = _node.TotalCount;
        if (total != _lastSnapshotCount && _node.TryReadState(_back))
        {
            _detailDirty |= DetailChanged(_front.Channels[Monitor.SelectedChannel], _back.Channels[Monitor.SelectedChannel]);
            (_front, _back) = (_back, _front);
            Monitor.State = _front;
            _lastSnapshotCount = total;
        }
        Monitor.Refresh(); // 変化した部分だけ更新。無入力時は受信ランプの消灯だけを反映する。
        var now = Stopwatch.GetTimestamp();
        if (Stopwatch.GetElapsedTime(_lastLogRefresh, now).TotalMilliseconds < 250) return;
        _lastLogRefresh = now;
        if (DataContext is MidiMonitorSettingsViewModel settings) settings.Refresh();
        if (_lastStatusCount != total || _lastStatusMode != _front.Mode)
        {
            Status.Text = string.Format(Strings.MidiMonitor_StatusFormat, _front.Mode ?? Strings.MidiMonitor_NotReceived, total);
            _lastStatusCount = total;
            _lastStatusMode = _front.Mode;
        }
        if (_detailDirty) RefreshDetail();
    }

    static bool DetailChanged(MidiMonitorChannelState before, MidiMonitorChannelState after) =>
        before.Program != after.Program || before.Percussion != after.Percussion || before.Pressure != after.Pressure ||
        before.Controllers[0] != after.Controllers[0] || before.Controllers[32] != after.Controllers[32] ||
        before.Controllers[1] != after.Controllers[1] || before.Controllers[64] != after.Controllers[64] ||
        before.Controllers[91] != after.Controllers[91] || before.Controllers[93] != after.Controllers[93] ||
        !before.Held.AsSpan().SequenceEqual(after.Held) || !before.Sustained.AsSpan().SequenceEqual(after.Sustained) ||
        !before.PolyPressure.AsSpan().SequenceEqual(after.PolyPressure);

    void RefreshDetail()
    {
        _detailDirty = false;
        int index = Monitor.SelectedChannel;
        var ch = _front.Channels[index];
        string Cc(int cc) => MidiMonitorView.Value(ch.Controllers[cc]);
        string part = ch.Percussion is true ? Strings.MidiMonitor_PartDrum : ch.Percussion is false ? Strings.MidiMonitor_PartNormal : Strings.MidiMonitor_NotReceived;
        string notes = string.Join(", ", Enumerable.Range(0, 128).Where(n => ch.Held[n] > 0 || ch.Sustained[n])
            .Select(n => $"{n}{(ch.Held[n] == 0 ? Strings.MidiMonitor_Held : ch.Held[n] > 1 ? $"(×{ch.Held[n]})" : "")}"));
        string pressure = string.Join(", ", Enumerable.Range(0, 128).Where(n => ch.PolyPressure[n] > 0)
            .Select(n => $"{n}:{ch.PolyPressure[n]}"));
        Detail.Text = string.Format(Strings.MidiMonitor_DetailFormat, index + 1, part, Cc(0), Cc(32), MidiMonitorView.Value(ch.Program, 1)) + "\n" +
            $"Mod：{Cc(1)}　Sustain：{Cc(64)}　Reverb：{Cc(91)}　Chorus：{Cc(93)}　Pressure：{MidiMonitorView.Value(ch.Pressure)}　Poly Pressure：{(pressure.Length == 0 ? "—" : pressure)}\n" +
            string.Format(Strings.MidiMonitor_NotesFormat, notes.Length == 0 ? Strings.MidiMonitor_NoNotes : notes);
    }

    void OnSessionChanged(object? sender, EventArgs e)
    {
        if (!ReferenceEquals(_session.GetNode(_nodeId), _node)) Close();
    }

    void OnClosed(object? sender, EventArgs e)
    {
        _timer.Stop();
        _timer.Tick -= OnTick;
        _session.Changed -= OnSessionChanged;
        Monitor.SelectedChannelChanged -= RefreshDetail;
        s_windows.Remove((_session, _nodeId));
    }

    void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) { Close(); e.Handled = true; }
    }
}
