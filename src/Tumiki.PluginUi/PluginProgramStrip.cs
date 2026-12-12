// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Tumiki.Plugins;
using Tumiki.PluginUi.Resources;

namespace Tumiki.PluginUi;

/// <summary>内蔵プリセットの選択欄。窓の表示やエディタの作り直しに合わせて、同期を開始・停止する。</summary>
internal sealed class PluginProgramStrip : Border, IDisposable
{
    readonly IPluginNode _node;
    readonly DispatcherTimer _timer;
    readonly int _programCount;
    readonly ComboBox _programBox;
    readonly TextBlock _programStatus;
    bool _syncing;

    public static PluginProgramStrip? Create(IPluginNode node, bool? showPrograms)
    {
        bool arePresets;
        IReadOnlyList<string> names;
        try
        {
            arePresets = node.ProgramsArePresets;
            names = arePresets ? node.GetProgramNames() : [];
        }
        catch
        {
            return null;
        }
        return ProgramStrip.IsAvailable(arePresets, names.Count)
            ? new PluginProgramStrip(node, names, ProgramStrip.ShouldShow(node.Format, arePresets, names.Count, showPrograms))
            : null;
    }

    PluginProgramStrip(IPluginNode node, IReadOnlyList<string> names, bool visible)
    {
        _node = node;
        _timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(500) };
        _timer.Tick += (_, _) => Sync();
        _programCount = names.Count;
        _programBox = new ComboBox { Width = 220, ItemsSource = names, VerticalContentAlignment = VerticalAlignment.Center };
        var current = _node.CurrentProgram(0);
        if (current >= 0 && current < names.Count) _programBox.SelectedIndex = current;
        _programBox.SelectionChanged += (_, _) =>
        {
            if (!_syncing && _programBox.SelectedIndex >= 0) SelectProgram(_programBox.SelectedIndex);
        };

        var previous = new Button { Content = "◀", Width = 26, Margin = new Thickness(0, 0, 4, 0), ToolTip = Strings.ProgramStrip_Previous };
        previous.Click += (_, _) => StepProgram(-1);
        var next = new Button { Content = "▶", Width = 26, Margin = new Thickness(4, 0, 0, 0), ToolTip = Strings.ProgramStrip_Next };
        next.Click += (_, _) => StepProgram(1);
        _programStatus = new TextBlock { Foreground = Brushes.Firebrick, Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };

        var strip = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(6, 4, 6, 4) };
        strip.Children.Add(new TextBlock { Text = Strings.ProgramStrip_Label, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) });
        strip.Children.Add(previous);
        strip.Children.Add(_programBox);
        strip.Children.Add(next);
        strip.Children.Add(_programStatus);

        Child = strip;
        Background = SystemColors.ControlBrush;
        BorderBrush = SystemColors.ControlDarkBrush;
        BorderThickness = new Thickness(0, 0, 0, 1);
        SetValue(System.Windows.Documents.TextElement.ForegroundProperty, SystemColors.ControlTextBrush);
        // 本体のプロセスでは、アプリの暗いテーマの暗黙のスタイル (白い文字など) が効いて、明るい帯の上で読めなくなる。
        // 空のスタイルで打ち消して、ブリッジの窓と同じ Windows 標準の見た目にする
        foreach (var type in new[] { typeof(TextBlock), typeof(Button), typeof(ComboBox), typeof(ComboBoxItem) })
            Resources[type] = new Style(type);
        DockPanel.SetDock(this, Dock.Top);
        if (!visible) Visibility = Visibility.Collapsed;
    }

    public void Resume()
    {
        if (Visibility != Visibility.Visible || _timer.IsEnabled) return;
        Sync(); // 休止中の変更を、定期更新を待たずに反映する。
        _timer.Start();
    }

    public void Pause() => _timer.Stop();

    public void Dispose() => Pause();

    void StepProgram(int delta)
    {
        if (_programBox == null || _programCount == 0) return;
        var index = Math.Clamp(Math.Max(0, _programBox.SelectedIndex) + delta, 0, _programCount - 1);
        _programBox.SelectedIndex = index; // SelectionChanged から SelectProgram が呼ばれる
    }

    void SelectProgram(int index)
    {
        try
        {
            _node.SelectProgram(index);
            if (_programStatus != null) _programStatus.Text = "";
        }
        catch (Exception ex)
        {
            if (_programStatus != null) _programStatus.Text = string.Format(Strings.ProgramStrip_SwitchFailed, ex.Message);
        }
    }

    /// <summary>プラグインが今選んでいるプログラムに、選択欄を合わせる。</summary>
    public void Sync()
    {
        if (_programBox == null) return;
        int current;
        try { current = _node.CurrentProgram(0); }
        catch { return; }
        if (current < 0 || current >= _programCount || current == _programBox.SelectedIndex) return;
        _syncing = true;
        try { _programBox.SelectedIndex = current; }
        finally { _syncing = false; }
    }
}
