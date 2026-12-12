// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using NAudio.Midi;
using Tumiki.Audio.Nodes;
using Tumiki.Resources;

namespace Tumiki.Views;

/// <summary>固定の鍵盤を共有し、変化したチャンネルの文字・ノート・受信ランプだけ更新する。</summary>
public sealed class MidiMonitorView : FrameworkElement
{
    const double HeaderHeight = 28, KeyboardLeft = 602;
    static readonly Typeface s_font = new("Segoe UI");
    static readonly Brush s_background = Brush(0x18, 0x1c, 0x22);
    static readonly Brush s_alternate = Brush(0x20, 0x25, 0x2c);
    static readonly Brush s_selected = Brush(0x2c, 0x42, 0x52);
    static readonly Brush s_text = Brush(0xe5, 0xe8, 0xeb);
    static readonly Brush s_dim = Brush(0x98, 0xa4, 0xb0);
    static readonly Brush s_green = Brush(0x4c, 0xc2, 0x7a);
    static readonly Brush s_orange = Brush(0xf0, 0xac, 0x52);
    static readonly Brush s_cyan = Brush(0x58, 0xbe, 0xdc);
    static readonly Brush s_white = Brush(0xe1, 0xe4, 0xe8);
    static readonly Brush s_black = Brush(0x15, 0x17, 0x1a);
    static readonly Pen s_border = Pen(Brush(0x45, 0x4d, 0x56), 0.5);
    static readonly Pen s_center = Pen(s_dim, 1);

    readonly record struct Values(int Program, bool? Percussion, int BankMsb, int BankLsb,
        int Velocity, int Notes, int Volume, int Expression, int Pan, int Bend);

    sealed class ChannelVisual
    {
        public readonly ContainerVisual Root = new();
        public readonly DrawingVisual Selection = new(), Frame = new(), Notes = new(), Labels = new(), Values = new(), Activity = new();
        public readonly byte[] NoteStates = new byte[128];
        public Values? ShownValues;
        public bool? ShownActivity, ShownSelection;
        public bool HasNotes;

        public ChannelVisual()
        {
            Root.Children.Add(Selection);
            Root.Children.Add(Frame);
            Root.Children.Add(Notes);
            Root.Children.Add(Labels);
            Root.Children.Add(Values);
            Root.Children.Add(Activity);
        }
    }

    readonly VisualCollection _visuals;
    readonly DrawingVisual _background = new();
    readonly ChannelVisual[] _channels = Enumerable.Range(0, 16).Select(_ => new ChannelVisual()).ToArray();
    readonly Rect[] _keyRects = new Rect[128];
    readonly Geometry[] _keyShapes = new Geometry[128];
    readonly byte[] _nextNotes = new byte[128];
    double _rowHeight, _pixelsPerDip = 1;
    bool _layoutReady;

    public MidiMonitorState? State { get; set; }
    public int SelectedChannel { get; private set; }
    public event Action? SelectedChannelChanged;

    public MidiMonitorView()
    {
        ClipToBounds = true;
        Focusable = true;
        ToolTip = Strings.MidiMonitor_ViewToolTip;
        _visuals = new VisualCollection(this) { _background };
        foreach (var channel in _channels) _visuals.Add(channel.Root);
    }

    protected override int VisualChildrenCount => _visuals.Count;
    protected override Visual GetVisualChild(int index) => _visuals[index];

    static Brush Brush(byte r, byte g, byte b)
    {
        var result = new SolidColorBrush(Color.FromRgb(r, g, b));
        result.Freeze();
        return result;
    }

    static Pen Pen(Brush brush, double width)
    {
        var result = new Pen(brush, width);
        result.Freeze();
        return result;
    }

    internal static string Value(int value, int offset = 0) => value < 0 ? "—" : (value + offset).ToString(CultureInfo.InvariantCulture);

    protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
    {
        base.OnRenderSizeChanged(sizeInfo);
        RebuildLayout();
    }

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        RebuildLayout();
    }

    void RebuildLayout()
    {
        double width = ActualWidth, height = ActualHeight;
        _pixelsPerDip = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        _layoutReady = width > KeyboardLeft + 40 && height > HeaderHeight + 16 * 6;
        using (var dc = _background.RenderOpen())
        {
            dc.DrawRectangle(s_background, null, new Rect(0, 0, width, height));
            if (_layoutReady)
            {
                Label(dc, "CH", 6, 6);
                Label(dc, "Program / Bank MSB:LSB", 44, 6);
                Label(dc, Strings.MidiMonitor_VelVoices, 228, 6);
                Label(dc, "Volume", 302, 6);
                Label(dc, "Expr", 374, 6);
                Label(dc, "Pan", 446, 6);
                Label(dc, "Bend", 518, 6);
                Label(dc, Strings.MidiMonitor_KeyboardLabel, KeyboardLeft, 6);
                _rowHeight = (height - HeaderHeight) / 16;
                for (int i = 0; i < 16; i++)
                    dc.DrawRectangle(i % 2 == 0 ? s_background : s_alternate, null,
                        new Rect(0, HeaderHeight + i * _rowHeight, width, _rowHeight));
            }
        }
        if (!_layoutReady)
        {
            foreach (var channel in _channels) channel.Root.Opacity = 0;
            return;
        }

        var area = new Rect(KeyboardLeft, 3, width - KeyboardLeft - 4, _rowHeight - 6);
        BuildKeyShapes(area);
        var keyboard = new DrawingGroup();
        using (var dc = keyboard.Open())
        {
            for (int n = 0; n < 128; n++)
                if (!IsBlack(n)) dc.DrawRectangle(s_white, s_border, _keyRects[n]);
            for (int n = 0; n < 128; n++)
                if (IsBlack(n)) dc.DrawRectangle(s_black, s_border, _keyRects[n]);
        }
        keyboard.Freeze();
        var labels = new DrawingGroup();
        using (var dc = labels.Open())
        {
            if (area.Height >= 22)
                for (int n = 12; n < 128; n += 24)
                    Label(dc, $"C{n / 12 - 1}", _keyRects[n].X, area.Bottom - 12, area.Width / 75 * 3, s_black, 9);
        }
        labels.Freeze();

        for (int i = 0; i < 16; i++)
        {
            var channel = _channels[i];
            channel.Root.Opacity = 1;
            channel.Root.Offset = new Vector(0, HeaderHeight + i * _rowHeight);
            using (var dc = channel.Frame.RenderOpen())
            {
                Label(dc, (i + 1).ToString("00"), 18, 4);
                MeterFrame(dc, 228, 66, false);
                MeterFrame(dc, 302, 64, false);
                MeterFrame(dc, 374, 64, false);
                MeterFrame(dc, 446, 64, true);
                MeterFrame(dc, 518, 76, true);
                dc.DrawDrawing(keyboard);
            }
            using (var dc = channel.Labels.RenderOpen()) dc.DrawDrawing(labels);
            channel.ShownValues = null;
            channel.ShownActivity = channel.ShownSelection = null;
            channel.HasNotes = false;
        }
        Refresh();
    }

    /// <summary>30fps 上限で呼ぶ。変化のない Visual の描画データには触れない。</summary>
    public void Refresh()
    {
        if (!_layoutReady || State is not { } state) return;
        long now = Stopwatch.GetTimestamp();
        for (int i = 0; i < 16; i++)
        {
            var ch = state.Channels[i];
            var visual = _channels[i];
            int notes = 0;
            for (int n = 0; n < 128; n++)
            {
                byte note = ch.Held[n] > 0 ? (byte)1 : ch.Sustained[n] ? (byte)2 : (byte)0;
                _nextNotes[n] = note;
                if (note != 0) notes++;
            }
            if (!visual.HasNotes || !_nextNotes.AsSpan().SequenceEqual(visual.NoteStates))
            {
                using var dc = visual.Notes.RenderOpen();
                for (int n = 0; n < 128; n++)
                    if (_nextNotes[n] != 0) dc.DrawGeometry(_nextNotes[n] == 1 ? s_green : s_orange, s_border, _keyShapes[n]);
                _nextNotes.CopyTo(visual.NoteStates, 0);
                visual.HasNotes = true;
            }

            var values = new Values(ch.Program, ch.Percussion, ch.Controllers[0], ch.Controllers[32],
                ch.Velocity, notes, ch.Controllers[7], ch.Controllers[11], ch.Controllers[10], ch.PitchBend);
            if (visual.ShownValues != values)
            {
                using var dc = visual.Values.RenderOpen();
                DrawValues(dc, values);
                visual.ShownValues = values;
            }
            bool active = ch.LastActivity > 0 && Stopwatch.GetElapsedTime(ch.LastActivity, now).TotalMilliseconds < 150;
            if (visual.ShownActivity != active)
            {
                using var dc = visual.Activity.RenderOpen();
                dc.DrawEllipse(active ? s_green : s_dim, null, new Point(10, _rowHeight / 2), 3, 3);
                visual.ShownActivity = active;
            }
            UpdateSelection(i);
        }
    }

    void UpdateSelection(int index)
    {
        var channel = _channels[index];
        bool selected = index == SelectedChannel;
        if (channel.ShownSelection == selected) return;
        using var dc = channel.Selection.RenderOpen();
        if (selected) dc.DrawRectangle(s_selected, null, new Rect(0, 0, ActualWidth, _rowHeight));
        channel.ShownSelection = selected;
    }

    void DrawValues(DrawingContext dc, Values values)
    {
        string name = values.Program < 0 ? Strings.MidiMonitor_NotReceived : values.Percussion is true ? "Drum kit" : PatchChangeEvent.GetPatchName(values.Program);
        Label(dc, $"{Value(values.Program, 1)}  {name}", 44, 2, 178);
        if (_rowHeight >= 28)
            Label(dc, $"Bank {Value(values.BankMsb)}:{Value(values.BankLsb)}", 44, _rowHeight - 13, 178, s_dim, 10);
        Meter(dc, 228, 66, values.Velocity, 127, $"{Value(values.Velocity)} / {values.Notes}", false);
        Meter(dc, 302, 64, values.Volume, 127, Value(values.Volume), false);
        Meter(dc, 374, 64, values.Expression, 127, Value(values.Expression), false);
        int pan = values.Pan;
        Meter(dc, 446, 64, pan, 128,
            pan < 0 ? "—" : pan == 64 ? "C" : pan < 64 ? $"L{64 - pan}" : $"R{pan - 64}", true);
        Meter(dc, 518, 76, values.Bend, 16384, values.Bend < 0 ? "—" : (values.Bend - 8192).ToString("+0;-0;0"), true);
    }

    void Label(DrawingContext dc, string text, double x, double y, double maxWidth = 200, Brush? brush = null, double size = 11)
    {
        var formatted = new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
            s_font, size, brush ?? s_text, _pixelsPerDip)
        {
            MaxTextWidth = Math.Max(1, maxWidth), MaxLineCount = 1, Trimming = TextTrimming.CharacterEllipsis,
        };
        dc.DrawText(formatted, new Point(x, y));
    }

    void MeterFrame(DrawingContext dc, double x, double width, bool centered)
    {
        var rect = new Rect(x, _rowHeight - 7, width, 4);
        dc.DrawRectangle(s_black, null, rect);
        if (centered) dc.DrawLine(s_center, new Point(x + width / 2, rect.Y - 1), new Point(x + width / 2, rect.Bottom + 1));
    }

    void Meter(DrawingContext dc, double x, double width, int value, int maximum, string text, bool centered)
    {
        if (value >= 0)
        {
            double end = x + width * Math.Clamp(value / (double)maximum, 0, 1);
            double start = centered ? x + width / 2 : x;
            dc.DrawRectangle(centered ? s_cyan : s_green, null,
                new Rect(Math.Min(start, end), _rowHeight - 7, Math.Max(1, Math.Abs(end - start)), 4));
        }
        Label(dc, text, x, 1, width, size: _rowHeight < 24 ? 9 : 11);
    }

    static bool IsBlack(int note) => note % 12 is 1 or 3 or 6 or 8 or 10;

    void BuildKeyShapes(Rect area)
    {
        double whiteWidth = area.Width / 75;
        int white = 0;
        for (int n = 0; n < 128; n++)
        {
            if (IsBlack(n))
                _keyRects[n] = new Rect(area.X + (white - 0.3) * whiteWidth, area.Y, whiteWidth * 0.6, area.Height * 0.62);
            else _keyRects[n] = new Rect(area.X + white++ * whiteWidth, area.Y, whiteWidth, area.Height);
        }
        for (int n = 0; n < 128; n++)
        {
            Geometry shape = new RectangleGeometry(_keyRects[n]);
            if (!IsBlack(n))
            {
                // 白鍵の点灯が隣の黒鍵を塗りつぶさないよう、黒鍵の領域を除く。
                if (n > 0 && IsBlack(n - 1))
                    shape = new CombinedGeometry(GeometryCombineMode.Exclude, shape, new RectangleGeometry(_keyRects[n - 1]));
                if (n < 127 && IsBlack(n + 1))
                    shape = new CombinedGeometry(GeometryCombineMode.Exclude, shape, new RectangleGeometry(_keyRects[n + 1]));
            }
            shape.Freeze();
            _keyShapes[n] = shape;
        }
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        Focus();
        double y = e.GetPosition(this).Y - HeaderHeight;
        if (_layoutReady && y >= 0) SelectChannel(Math.Clamp((int)(y / _rowHeight), 0, 15));
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Key is Key.Up or Key.Down)
        {
            SelectChannel(Math.Clamp(SelectedChannel + (e.Key == Key.Up ? -1 : 1), 0, 15));
            e.Handled = true;
        }
    }

    void SelectChannel(int channel)
    {
        if (channel == SelectedChannel) return;
        int previous = SelectedChannel;
        SelectedChannel = channel;
        if (_layoutReady) { UpdateSelection(previous); UpdateSelection(channel); }
        SelectedChannelChanged?.Invoke();
    }
}
