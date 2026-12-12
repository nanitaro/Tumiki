// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using Tumiki.ViewModels;

namespace Tumiki.Views;

/// <summary>
/// アナライザーの表示 (スペクトラム / 波形)。表示されている間だけ、30 回 / 秒ほど DataContext (AnalyzerSettingsViewModel) から絵をもらって描く。
/// 全体の画面の更新 (250 ms ごと) では粗すぎるので、自分のタイマーを持つ。
/// </summary>
public sealed class AnalyzerView : FrameworkElement
{
    static readonly Brush s_background = Freeze(new SolidColorBrush(Color.FromRgb(0x14, 0x14, 0x14)));
    static readonly Pen s_grid = Freeze(new Pen(new SolidColorBrush(Color.FromRgb(0x38, 0x38, 0x38)), 1));
    static readonly Pen s_line = Freeze(new Pen(new SolidColorBrush(Color.FromRgb(0x4C, 0xC2, 0x7A)), 1.5));
    static readonly Pen s_peak = Freeze(new Pen(new SolidColorBrush(Color.FromArgb(0x80, 0xF0, 0x9A, 0x3E)), 1));
    static readonly Brush s_label = Freeze(new SolidColorBrush(Color.FromRgb(0x90, 0x90, 0x90)));
    static readonly Typeface s_typeface = new("Segoe UI");

    readonly DispatcherTimer _timer = new(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(33) };
    readonly VisualCollection _visuals;
    readonly DrawingVisual _grid = new(), _peak = new(), _line = new();
    Point[] _shownLine = [], _shownPeak = [];
    bool _gridDirty = true, _geometryDirty = true;
    bool? _shownSpectrum;
    int _shownSampleRate;

    public AnalyzerView()
    {
        ClipToBounds = true;
        _visuals = new VisualCollection(this) { _grid, _peak, _line };
        _timer.Tick += (_, _) =>
        {
            if (IsVisible && Window.GetWindow(this)?.WindowState != WindowState.Minimized) RefreshFrame();
        };
        Loaded += (_, _) => { RefreshFrame(); if (IsVisible) _timer.Start(); };
        Unloaded += (_, _) => _timer.Stop();
        IsVisibleChanged += (_, _) =>
        {
            if (IsLoaded && IsVisible) { RefreshFrame(); _timer.Start(); }
            else _timer.Stop();
        };
        DataContextChanged += (_, _) => { if (IsLoaded && IsVisible) RefreshFrame(); };
    }

    protected override int VisualChildrenCount => _visuals.Count;
    protected override Visual GetVisualChild(int index) => _visuals[index];

    protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
    {
        base.OnRenderSizeChanged(sizeInfo);
        _gridDirty = _geometryDirty = true;
        RefreshFrame();
    }

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        _gridDirty = _geometryDirty = true;
        RefreshFrame();
    }

    static T Freeze<T>(T freezable) where T : Freezable
    {
        freezable.Freeze();
        return freezable;
    }

    void RefreshFrame()
    {
        var w = ActualWidth;
        var h = ActualHeight;
        var frame = w >= 10 && h >= 10 && DataContext is AnalyzerSettingsViewModel vm ? vm.NextFrame() : null;
        if (_gridDirty || _shownSpectrum != frame?.IsSpectrum || _shownSampleRate != (frame?.SampleRate ?? 0))
        {
            using var dc = _grid.RenderOpen();
            dc.DrawRectangle(s_background, null, new Rect(0, 0, w, h));
            if (frame is { IsSpectrum: true }) DrawSpectrumGrid(dc, w, h, frame.SampleRate);
            else if (frame != null) DrawScopeGrid(dc, w, h);
            _shownSpectrum = frame?.IsSpectrum;
            _shownSampleRate = frame?.SampleRate ?? 0;
            _gridDirty = false;
        }
        UpdateLine(_peak, s_peak, frame?.Peak, ref _shownPeak, w, h);
        UpdateLine(_line, s_line, frame?.Line, ref _shownLine, w, h);
        _geometryDirty = false;
    }

    void UpdateLine(DrawingVisual visual, Pen pen, Point[]? points, ref Point[] shown, double w, double h)
    {
        var next = points ?? [];
        if (!_geometryDirty && SamePoints(next, shown)) return;
        using var dc = visual.RenderOpen();
        DrawLine(dc, pen, next, w, h);
        if (shown.Length != next.Length) shown = new Point[next.Length];
        next.CopyTo(shown, 0);
    }

    static bool SamePoints(Point[] left, Point[] right)
    {
        if (left.Length != right.Length) return false;
        // Point の汎用比較で生じる boxing を避け、定常時のメモリ確保も抑える。
        for (int i = 0; i < left.Length; i++)
            if (left[i] != right[i]) return false;
        return true;
    }

    void DrawSpectrumGrid(DrawingContext dc, double w, double h, int sampleRate)
    {
        var nyquist = sampleRate / 2.0;
        var logRange = Math.Log10(nyquist / 20);
        foreach (var (hz, label) in new[] { (100.0, "100"), (1000.0, "1k"), (10000.0, "10k") })
        {
            if (hz >= nyquist) continue;
            var x = Math.Log10(hz / 20) / logRange * w;
            dc.DrawLine(s_grid, new Point(x, 0), new Point(x, h));
            DrawLabel(dc, label, x + 2, h - 14);
        }
        for (var db = -20; db > AnalyzerSettingsViewModel.FloorDb; db -= 20)
        {
            var y = db / AnalyzerSettingsViewModel.FloorDb * h;
            dc.DrawLine(s_grid, new Point(0, y), new Point(w, y));
            DrawLabel(dc, db.ToString(CultureInfo.InvariantCulture), 2, y + 1);
        }
    }

    void DrawScopeGrid(DrawingContext dc, double w, double h)
    {
        dc.DrawLine(s_grid, new Point(0, h / 2), new Point(w, h / 2));
        DrawLabel(dc, "+1", 2, 1);
        DrawLabel(dc, "-1", 2, h - 14);
    }

    void DrawLabel(DrawingContext dc, string text, double x, double y)
    {
        var formatted = new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, s_typeface, 10, s_label,
            VisualTreeHelper.GetDpi(this).PixelsPerDip);
        dc.DrawText(formatted, new Point(x, y));
    }

    static void DrawLine(DrawingContext dc, Pen pen, Point[] points, double w, double h)
    {
        if (points.Length < 2) return;
        var geometry = new StreamGeometry();
        using (var context = geometry.Open())
        {
            context.BeginFigure(new Point(points[0].X * w, points[0].Y * h), false, false);
            for (int i = 1; i < points.Length; i++) context.LineTo(new Point(points[i].X * w, points[i].Y * h), true, false);
        }
        geometry.Freeze();
        dc.DrawGeometry(null, pen, geometry);
    }
}
