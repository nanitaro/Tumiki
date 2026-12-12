// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Tumiki.Views;

namespace Tumiki.Ui.Tests;

public sealed class FineSliderDragTests
{
    [Fact]
    public void 微調整は通常の十分の一で連続値を丸めずバインド先へ送る() => Sta(() =>
    {
        var source = new ValueSource { Value = 0.5123456789 };
        var slider = new Slider { Minimum = 0, Maximum = 1 };
        slider.SetBinding(RangeBase.ValueProperty, new Binding(nameof(ValueSource.Value)) { Source = source, Mode = BindingMode.TwoWay });
        using var state = new FineSliderDrag.DragState(slider, () => true);
        var track = Layout(slider);
        var expected = source.Value + track.ValueFromDistance(1, 0) / 10;
        Start(track);
        Drag(track, 1);
        Assert.Equal(expected, slider.Value, 12);
        Assert.Equal(expected, source.Value, 12);
        Assert.NotEqual(Math.Round(source.Value, 2), source.Value);
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void 通常ドラッグの動作を変えない(bool stepped) => Sta(() =>
    {
        var original = new Slider { Minimum = 0, Maximum = 1, Value = 0.5, IsSnapToTickEnabled = stepped, TickFrequency = 0.1 };
        var improved = new Slider { Minimum = 0, Maximum = 1, Value = 0.5, IsSnapToTickEnabled = stepped, TickFrequency = 0.1 };
        using var state = new FineSliderDrag.DragState(improved, () => false);
        var originalTrack = Layout(original);
        var improvedTrack = Layout(improved);
        Start(originalTrack);
        Start(improvedTrack);
        foreach (var distance in new[] { 1d, 10d, -3d, 40d, -20d })
        {
            Drag(originalTrack, distance);
            Drag(improvedTrack, distance);
            Assert.Equal(original.Value, improved.Value);
        }
    });

    [Fact]
    public void ドラッグ途中の切替では現在値から連続して動く() => Sta(() =>
    {
        var fine = false;
        var slider = new Slider { Minimum = 0, Maximum = 1, Value = 0.5 };
        using var state = new FineSliderDrag.DragState(slider, () => fine);
        var track = Layout(slider);
        Start(track);
        Drag(track, 10);
        var normal = slider.Value;
        fine = true;
        Drag(track, 0);
        Assert.Equal(normal, slider.Value);
        var expected = normal + track.ValueFromDistance(10, 0) / 10;
        Drag(track, 10);
        Assert.Equal(expected, slider.Value, 12);
        fine = false;
        Drag(track, 0);
        Assert.Equal(expected, slider.Value, 12);
        expected += track.ValueFromDistance(10, 0);
        Drag(track, 10);
        Assert.Equal(expected, slider.Value, 12);
    });

    [Fact]
    public void 段階式では小さな移動を累積して既定の段に合わせる() => Sta(() =>
    {
        var slider = new Slider { Minimum = 0, Maximum = 1, Value = 0.5, IsSnapToTickEnabled = true, TickFrequency = 0.1 };
        using var state = new FineSliderDrag.DragState(slider, () => true);
        var track = Layout(slider);
        Start(track);
        var distance = 0.01 * 10 / track.ValueFromDistance(1, 0);
        Drag(track, distance);
        Assert.Equal(0.5, slider.Value);
        for (int i = 0; i < 6; i++) Drag(track, distance);
        Assert.Equal(0.6, slider.Value, 12);
    });

    [Fact]
    public void 範囲端からすぐ逆方向へ調整できる() => Sta(() =>
    {
        var slider = new Slider { Minimum = 0, Maximum = 1, Value = 0.5 };
        using var state = new FineSliderDrag.DragState(slider, () => true);
        var track = Layout(slider);
        Start(track);
        Drag(track, 100000);
        Assert.Equal(1, slider.Value);
        Drag(track, -1);
        Assert.True(slider.Value < 1);
        Drag(track, -100000);
        Assert.Equal(0, slider.Value);
        Drag(track, 1);
        Assert.True(slider.Value > 0);
    });

    [Fact]
    public void ドラッグ再開では前回の累積量を持ち越さない() => Sta(() =>
    {
        var slider = new Slider { Minimum = 0, Maximum = 1, Value = 0.5 };
        using var state = new FineSliderDrag.DragState(slider, () => true);
        var track = Layout(slider);
        Start(track);
        Drag(track, 10);
        track.Thumb.RaiseEvent(new DragCompletedEventArgs(10, 0, false) { RoutedEvent = Thumb.DragCompletedEvent });
        slider.Value = 0.2;
        Start(track);
        Drag(track, 0);
        Assert.Equal(0.2, slider.Value);
    });

    [Fact]
    public void 有効化と無効化で現在値や外観や標準設定を変えない() => Sta(() =>
    {
        var slider = new Slider { Minimum = 0, Maximum = 1, Value = 0.5123456789, IsMoveToPointEnabled = true,
            SmallChange = 0.01, LargeChange = 0.1 };
        var track = Layout(slider);
        var original = Pixels(slider);
        FineSliderDrag.SetIsEnabled(slider, true);
        FineSliderDrag.SetIsEnabled(slider, false);
        FineSliderDrag.SetIsEnabled(slider, true);
        Assert.Equal(0.5123456789, slider.Value);
        Assert.True(slider.IsMoveToPointEnabled);
        Assert.Equal(0.01, slider.SmallChange);
        Assert.Equal(0.1, slider.LargeChange);
        Assert.Equal(original, Pixels(slider));
        Assert.Same(track, slider.Template.FindName("PART_Track", slider));
    });

    static byte[] Pixels(Visual visual)
    {
        var bitmap = new RenderTargetBitmap(400, 40, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        var pixels = new byte[400 * 40 * 4];
        bitmap.CopyPixels(pixels, 400 * 4, 0);
        return pixels;
    }

    static Track Layout(Slider slider)
    {
        var host = new Grid { Children = { slider } };
        host.Measure(new Size(400, 40));
        host.Arrange(new Rect(0, 0, 400, 40));
        host.UpdateLayout();
        return Assert.IsType<Track>(slider.Template.FindName("PART_Track", slider));
    }

    static void Start(Track track) => track.Thumb.RaiseEvent(new DragStartedEventArgs(0, 0) { RoutedEvent = Thumb.DragStartedEvent });
    static void Drag(Track track, double distance) => track.Thumb.RaiseEvent(new DragDeltaEventArgs(distance, 0) { RoutedEvent = Thumb.DragDeltaEvent });

    static void Sta(Action action)
    {
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try { action(); }
            catch (Exception e) { error = e; }
            finally { System.Windows.Threading.Dispatcher.CurrentDispatcher.InvokeShutdown(); }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (error != null) ExceptionDispatchInfo.Capture(error).Throw();
    }

    sealed class ValueSource : DependencyObject
    {
        public static readonly DependencyProperty ValueProperty = DependencyProperty.Register(nameof(Value), typeof(double), typeof(ValueSource));
        public double Value { get => (double)GetValue(ValueProperty); set => SetValue(ValueProperty, value); }
    }
}
