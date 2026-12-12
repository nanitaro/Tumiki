// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Tumiki.Views;

namespace Tumiki.Ui.Tests;

public sealed class NumericSliderTests
{
    [Theory]
    [InlineData(3.27, 1, 4, 3)]
    [InlineData(3.27, 0.1, 3.3, 3.2)]
    [InlineData(-3.27, 0.1, -3.2, -3.3)]
    [InlineData(0.03, 0.01, 0.04, 0.02)]
    public void 途中の値から次の刻みへ進める(double value, double step, double up, double down)
    {
        Assert.Equal(up, SliderValueMath.Next(value, step, -100, 100, 1), 10);
        Assert.Equal(down, SliderValueMath.Next(value, step, -100, 100, -1), 10);
    }

    [Fact]
    public void 最小値が半端でもゼロを基準に丸めて範囲内に収める()
    {
        Assert.Equal(0.3, SliderValueMath.Snap(0.31, 0.1, 0.25, 4), 10);
        Assert.Equal(0.25, SliderValueMath.Snap(0.25, 0.1, 0.25, 4), 10);
        Assert.Equal(0.95, SliderValueMath.Next(0.95, 0.01, 0, 0.95, 1), 10);
    }

    [Fact]
    public void 標準スライダーのサイズと描画を変えない() => Sta(() =>
    {
        var original = new Slider { Minimum = -60, Maximum = 12, Value = -3.27 };
        var improved = CreateSlider(-60, 12, 0.1, -3.27);
        var originalHost = new Grid { Children = { original } };
        var improvedHost = new Grid { Children = { improved } };
        foreach (var host in new[] { originalHost, improvedHost })
        {
            host.Measure(new Size(400, 40));
            host.Arrange(new Rect(0, 0, 400, 40));
            host.UpdateLayout();
        }
        Assert.NotNull(original.Template);
        Assert.Same(original.Template, improved.Template);
        Assert.Equal(original.DesiredSize, improved.DesiredSize);
        Assert.Equal(Pixels(originalHost), Pixels(improvedHost));
    });

    static byte[] Pixels(Visual visual)
    {
        var bitmap = new RenderTargetBitmap(400, 40, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        var pixels = new byte[400 * 40 * 4];
        bitmap.CopyPixels(pixels, 400 * 4, 0);
        Assert.Contains(pixels, pixel => pixel != 0);
        return pixels;
    }

    [Fact]
    public void 読み込みと範囲変更では保存済みの値を書き換えない() => Sta(() =>
    {
        var source = new ValueSource { Value = 0.123456 };
        var editor = CreateSlider(0, 4, 0.01);
        editor.SetBinding(RangeBase.ValueProperty, new Binding(nameof(ValueSource.Value)) { Source = source, Mode = BindingMode.TwoWay });
        editor.Maximum = 2;
        Assert.Equal(0.123456, source.Value);
        Assert.Equal(0.123456, editor.Value);
    });

    [Fact]
    public void キー操作は現在値から刻みに揃いバインド先にも反映される() => Sta(() =>
    {
        var source = new ValueSource { Value = -3.27 };
        var editor = CreateSlider(-60, 12, 0.1);
        editor.SetBinding(RangeBase.ValueProperty, new Binding(nameof(ValueSource.Value)) { Source = source, Mode = BindingMode.TwoWay });
        var slider = editor;
        Slider.IncreaseSmall.Execute(null, slider);
        Assert.Equal(-3.2, source.Value, 10);
        Slider.DecreaseSmall.Execute(null, slider);
        Assert.Equal(-3.3, source.Value, 10);
        Press(slider, Key.Home);
        Assert.Equal(-60, source.Value);
        Press(slider, Key.End);
        Assert.Equal(12, source.Value);
    });

    [Fact]
    public void ドラッグの移動は刻みに揃いバインド先にも反映される() => Sta(() =>
    {
        var source = new ValueSource { Value = 440.27 };
        var editor = CreateSlider(20, 2000, 1);
        editor.SetBinding(RangeBase.ValueProperty, new Binding(nameof(ValueSource.Value)) { Source = source, Mode = BindingMode.TwoWay });
        var host = new Grid { Children = { editor } };
        host.Measure(new Size(400, 40));
        host.Arrange(new Rect(0, 0, 400, 40));
        host.UpdateLayout();
        var slider = editor;
        var track = Assert.IsType<Track>(slider.Template.FindName("PART_Track", slider));
        track.Thumb.RaiseEvent(new DragStartedEventArgs(0, 0) { RoutedEvent = Thumb.DragStartedEvent });
        track.Thumb.RaiseEvent(new DragDeltaEventArgs(10, 0) { RoutedEvent = Thumb.DragDeltaEvent });
        Assert.True(source.Value > 440.27);
        Assert.Equal(Math.Round(source.Value), source.Value);
        Assert.Equal(source.Value, editor.Value);
    });

    [Theory]
    [InlineData("440", 440)]
    [InlineData("440.4", 440)]
    [InlineData("2001", 443.27)]
    [InlineData("NaN", 443.27)]
    [InlineData("abc", 443.27)]
    public void 数値入力の確定と範囲チェック(string text, double expected) => Sta(() =>
    {
        var editor = CreateSlider(20, 2000, 1, 443.27);
        var input = new TextBox();
        NumericSlider.SetInputTarget(input, editor);
        input.Text = text;
        Press(input, Key.Enter);
        Assert.Equal(expected, editor.Value, 10);
    });

    [Fact]
    public void 未編集の確定や取消では細かい値を丸めない() => Sta(() =>
    {
        var editor = CreateSlider(0, 1, 0.01, 0.123456);
        var input = new TextBox();
        NumericSlider.SetInputTarget(input, editor);
        Press(input, Key.Enter);
        Assert.Equal(0.123456, editor.Value);
        input.Text = "0.5";
        Press(input, Key.Escape);
        Assert.Equal(0.123456, editor.Value);
        Assert.Equal("0.123456", input.Text);
    });

    static Slider CreateSlider(double minimum, double maximum, double step, double value = 0)
    {
        var slider = new Slider { Minimum = minimum, Maximum = maximum, Value = value };
        NumericSlider.SetStep(slider, step);
        return slider;
    }

    static void Press(UIElement input, Key key)
    {
        using var source = new HwndSource(new HwndSourceParameters("NumericSlider test") { WindowStyle = 0, Width = 1, Height = 1 });
        var args = new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, key) { RoutedEvent = Keyboard.PreviewKeyDownEvent };
        input.RaiseEvent(args);
        if (!args.Handled)
        {
            args.RoutedEvent = Keyboard.KeyDownEvent;
            input.RaiseEvent(args);
        }
    }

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
