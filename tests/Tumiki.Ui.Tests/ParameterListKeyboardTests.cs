// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using Tumiki.Views;

namespace Tumiki.Ui.Tests;

public sealed class ParameterListKeyboardTests
{
    [Fact]
    public void 上下キーはつまみからでも選択だけを移動する() => Sta(() =>
    {
        var rows = new[] { new Row(0.4), new Row(0.5), new Row(0.6) };
        var list = CreateList(rows);
        list.SelectedIndex = 1;
        Press(SliderAt(list, 1), Key.Down);
        Assert.Equal(2, list.SelectedIndex);
        Assert.Equal(new[] { 0.4, 0.5, 0.6 }, rows.Select(row => row.Value));
        Press(SliderAt(list, 2), Key.Up);
        Assert.Equal(1, list.SelectedIndex);
        Press(SliderAt(list, 1), Key.Up);
        Press(SliderAt(list, 0), Key.Up);
        Assert.Equal(0, list.SelectedIndex);
        Assert.Equal(new[] { 0.4, 0.5, 0.6 }, rows.Select(row => row.Value));
    });

    [Theory]
    [InlineData(Key.Left, ModifierKeys.None, 0.502345)]
    [InlineData(Key.Right, ModifierKeys.None, 0.522345)]
    [InlineData(Key.Left, ModifierKeys.Shift, 0.511345)]
    [InlineData(Key.Right, ModifierKeys.Shift, 0.513345)]
    public void 連続値の通常調整と微調整を選択項目に送る(Key key, ModifierKeys modifiers, double expected) => Sta(() =>
    {
        var rows = new[] { new Row(0.4), new Row(0.512345) };
        var list = CreateList(rows);
        list.SelectedIndex = 1;
        Assert.True(ParameterListKeyboard.HandleKey(list, key, modifiers));
        Assert.Equal(expected, rows[1].Value, 12);
        Assert.Equal(0.4, rows[0].Value);
        Assert.Equal(1, list.SelectedIndex);
    });

    [Fact]
    public void つまみで左右キーを押しても二重に調整されない() => Sta(() =>
    {
        var row = new Row(0.5);
        var list = CreateList([row]);
        list.SelectedIndex = 0;
        Press(SliderAt(list, 0), Key.Right);
        Assert.Equal(0.51, row.Value, 12);
        Press(SliderAt(list, 0), Key.Left);
        Assert.Equal(0.5, row.Value, 12);
    });

    [Theory]
    [InlineData(ModifierKeys.None)]
    [InlineData(ModifierKeys.Shift)]
    public void 段階式はシフトの有無によらず三分の一刻みで一段進む(ModifierKeys modifiers) => Sta(() =>
    {
        var row = new Row(1d / 3, 3);
        var list = CreateList([row]);
        list.SelectedIndex = 0;
        ParameterListKeyboard.HandleKey(list, Key.Right, modifiers);
        Assert.Equal(2d / 3, row.Value);
        ParameterListKeyboard.HandleKey(list, Key.Left, modifiers);
        Assert.Equal(1d / 3, row.Value);
    });

    [Fact]
    public void 値の上下限と選択の端では範囲を超えない() => Sta(() =>
    {
        var row = new Row(0.9999);
        var list = CreateList([row]);
        list.SelectedIndex = 0;
        ParameterListKeyboard.HandleKey(list, Key.Right, ModifierKeys.Shift);
        Assert.Equal(1, row.Value);
        ParameterListKeyboard.HandleKey(list, Key.Down, ModifierKeys.None);
        Assert.Equal(0, list.SelectedIndex);
        row.Value = 0.0001;
        ParameterListKeyboard.HandleKey(list, Key.Left, ModifierKeys.Shift);
        Assert.Equal(0, row.Value);
        ParameterListKeyboard.HandleKey(list, Key.Up, ModifierKeys.None);
        Assert.Equal(0, list.SelectedIndex);
    });

    [Fact]
    public void フィルター後の表示順で移動して選択項目だけを調整する() => Sta(() =>
    {
        var rows = new[] { new Row(0.1), new Row(0.2), new Row(0.3), new Row(0.4) };
        var view = CollectionViewSource.GetDefaultView(rows);
        view.Filter = item => !ReferenceEquals(item, rows[1]);
        var list = CreateList(rows);
        list.ItemsSource = view;
        list.UpdateLayout();
        list.SelectedIndex = 0;
        ParameterListKeyboard.HandleKey(list, Key.Down, ModifierKeys.None);
        Assert.Same(rows[2], list.SelectedItem);
        ParameterListKeyboard.HandleKey(list, Key.Right, ModifierKeys.None);
        Assert.Equal(0.31, rows[2].Value, 12);
        Assert.Equal(0.2, rows[1].Value);
    });

    [Fact]
    public void 仮想化された画面外の項目もスクロールして調整できる() => Sta(() =>
    {
        var rows = Enumerable.Range(0, 60).Select(_ => new Row(0.5)).ToArray();
        var list = CreateList(rows);
        list.SelectedIndex = 0;
        for (int i = 0; i < 50; i++) ParameterListKeyboard.HandleKey(list, Key.Down, ModifierKeys.None);
        Assert.Equal(50, list.SelectedIndex);
        Assert.NotNull(list.ItemContainerGenerator.ContainerFromIndex(50));
        ParameterListKeyboard.HandleKey(list, Key.Right, ModifierKeys.Shift);
        Assert.Equal(0.501, rows[50].Value, 12);
        Assert.Equal(0.5, rows[0].Value);
    });

    [Fact]
    public void つまみの項目と選択が異なる場合は操作元に合わせる() => Sta(() =>
    {
        var rows = new[] { new Row(0.4), new Row(0.5) };
        var list = CreateList(rows);
        list.SelectedIndex = 0;
        Press(SliderAt(list, 1), Key.Right);
        Assert.Equal(1, list.SelectedIndex);
        Assert.Equal(0.51, rows[1].Value, 12);
        Assert.Equal(0.4, rows[0].Value);
    });

    [Fact]
    public void つまみにフォーカスが移るとその項目が選択される() => Sta(() =>
    {
        var rows = new[] { new Row(0.4), new Row(0.5) };
        var list = CreateList(rows);
        list.SelectedIndex = 0;
        var slider = SliderAt(list, 1);
        slider.RaiseEvent(new KeyboardFocusChangedEventArgs(Keyboard.PrimaryDevice, 0, null, slider)
        {
            RoutedEvent = Keyboard.GotKeyboardFocusEvent,
        });
        Assert.Equal(1, list.SelectedIndex);
        Assert.Equal(0.5, rows[1].Value);
    });

    [Fact]
    public void 未選択や空一覧で左右を押しても値を書き換えない() => Sta(() =>
    {
        var row = new Row(0.5);
        var list = CreateList([row]);
        ParameterListKeyboard.HandleKey(list, Key.Right, ModifierKeys.None);
        Assert.Equal(0.5, row.Value);
        ParameterListKeyboard.HandleKey(list, Key.Down, ModifierKeys.None);
        Assert.Equal(0, list.SelectedIndex);
        list.ItemsSource = Array.Empty<Row>();
        Assert.True(ParameterListKeyboard.HandleKey(list, Key.Down, ModifierKeys.None));
        Assert.True(ParameterListKeyboard.HandleKey(list, Key.Left, ModifierKeys.Shift));
    });

    [Fact]
    public void 検索欄のカーソル移動や他のショートカットは処理しない() => Sta(() =>
    {
        var list = CreateList([new Row(0.5)]);
        Assert.False(ParameterListKeyboard.HandleKey(list, Key.Left, ModifierKeys.Control));
        Assert.False(ParameterListKeyboard.HandleKey(list, Key.Right, ModifierKeys.Alt));
        Assert.False(ParameterListKeyboard.HandleKey(list, Key.Tab, ModifierKeys.None));
        var search = new TextBox { Text = "filter", CaretIndex = 3 };
        var host = (Grid)list.Parent;
        host.Children.Add(search);
        Assert.False(Press(search, Key.Left));
        Assert.Equal(-1, list.SelectedIndex);
    });

    static ListBox CreateList(Row[] rows)
    {
        var list = new ListBox { ItemsSource = rows, HorizontalContentAlignment = HorizontalAlignment.Stretch };
        list.ItemTemplate = (DataTemplate)XamlReader.Parse("""
            <DataTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation">
                <Slider Minimum="0" Maximum="1" Value="{Binding Value, Mode=TwoWay}"
                        IsSnapToTickEnabled="{Binding IsStepped}" TickFrequency="{Binding TickFrequency}" />
            </DataTemplate>
            """);
        list.ItemContainerStyle = new Style(typeof(ListBoxItem)) { Setters = { new Setter(FrameworkElement.HeightProperty, 40d) } };
        ParameterListKeyboard.SetIsEnabled(list, true);
        var host = new Grid { Children = { list } };
        host.Measure(new Size(400, 140));
        host.Arrange(new Rect(0, 0, 400, 140));
        host.UpdateLayout();
        return list;
    }

    static Slider SliderAt(ListBox list, int index)
    {
        list.ScrollIntoView(list.Items[index]);
        list.UpdateLayout();
        return Assert.IsType<Slider>(FindSlider((DependencyObject)list.ItemContainerGenerator.ContainerFromIndex(index)));
    }

    static Slider? FindSlider(DependencyObject parent)
    {
        if (parent is Slider slider) return slider;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
            if (FindSlider(VisualTreeHelper.GetChild(parent, i)) is { } child) return child;
        return null;
    }

    static bool Press(UIElement target, Key key)
    {
        using var source = new HwndSource(new HwndSourceParameters("Parameter list test") { WindowStyle = 0, Width = 1, Height = 1 });
        var args = new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, key) { RoutedEvent = Keyboard.PreviewKeyDownEvent };
        target.RaiseEvent(args);
        var intercepted = args.Handled;
        if (!intercepted)
        {
            args.RoutedEvent = Keyboard.KeyDownEvent;
            target.RaiseEvent(args);
        }
        return intercepted;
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

    sealed class Row : DependencyObject
    {
        readonly int _steps;
        public Row(double value, int steps = 0) { Value = value; _steps = steps; }
        public static readonly DependencyProperty ValueProperty = DependencyProperty.Register(nameof(Value), typeof(double), typeof(Row));
        public double Value { get => (double)GetValue(ValueProperty); set => SetValue(ValueProperty, value); }
        public bool IsStepped => _steps > 0;
        public double TickFrequency => _steps > 0 ? 1d / _steps : 1;
    }
}
