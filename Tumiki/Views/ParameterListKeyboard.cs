// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace Tumiki.Views;

/// <summary>パラメータ一覧では上下で項目を選び、左右で選択項目の値を調整する。</summary>
public static class ParameterListKeyboard
{
    public static readonly DependencyProperty IsEnabledProperty = DependencyProperty.RegisterAttached("IsEnabled", typeof(bool), typeof(ParameterListKeyboard),
        new PropertyMetadata(false, OnIsEnabledChanged));
    public static bool GetIsEnabled(DependencyObject target) => (bool)target.GetValue(IsEnabledProperty);
    public static void SetIsEnabled(DependencyObject target, bool value) => target.SetValue(IsEnabledProperty, value);

    static void OnIsEnabledChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not ListBox list) return;
        list.PreviewKeyDown -= OnPreviewKeyDown;
        list.GotKeyboardFocus -= OnGotKeyboardFocus;
        if (!(bool)e.NewValue) return;
        list.PreviewKeyDown += OnPreviewKeyDown;
        list.GotKeyboardFocus += OnGotKeyboardFocus;
    }

    static void OnPreviewKeyDown(object sender, KeyEventArgs e) =>
        e.Handled = HandleKey((ListBox)sender, e.Key, Keyboard.Modifiers, e.OriginalSource as DependencyObject);

    static void OnGotKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        var list = (ListBox)sender;
        // つまみをクリックしたときも、その項目をキーボード操作の対象にする。
        if (e.NewFocus is DependencyObject focused && ItemsControl.ContainerFromElement(list, focused) is ListBoxItem item)
            item.SetCurrentValue(ListBoxItem.IsSelectedProperty, true);
    }

    internal static bool HandleKey(ListBox list, Key key, ModifierKeys modifiers, DependencyObject? source = null)
    {
        if ((modifiers & ~ModifierKeys.Shift) != 0 || key is not (Key.Up or Key.Down or Key.Left or Key.Right)) return false;
        if (list.Items.Count == 0) return true;

        var index = list.SelectedIndex;
        if (source != null && ItemsControl.ContainerFromElement(list, source) is ListBoxItem focusedItem)
            index = list.ItemContainerGenerator.IndexFromContainer(focusedItem);

        if (key is Key.Up or Key.Down)
        {
            index = index < 0 ? (key == Key.Up ? list.Items.Count - 1 : 0)
                : Math.Clamp(index + (key == Key.Up ? -1 : 1), 0, list.Items.Count - 1);
            SelectItem(list, index)?.Focus();
            return true;
        }

        // 未選択で左右を押しても、暗黙に別のパラメータを書き換えない。
        if (index < 0) return true;
        var container = SelectItem(list, index);
        if (container == null || FindSlider(container) is not { IsEnabled: true } slider) return true;

        var direction = key == Key.Right ? 1 : -1;
        double value;
        if (slider.IsSnapToTickEnabled && slider.TickFrequency > 0)
        {
            // 段階式は Shift の有無によらず次の1段へ進む。1/3 などの刻みもそのまま使う。
            var position = (slider.Value - slider.Minimum) / slider.TickFrequency;
            var next = direction > 0 ? Math.Floor(position + 1e-9) + 1 : Math.Ceiling(position - 1e-9) - 1;
            value = slider.Minimum + next * slider.TickFrequency;
        }
        else
        {
            var step = (modifiers & ModifierKeys.Shift) != 0 ? 0.001 : 0.01;
            value = slider.Value + direction * step;
        }
        slider.SetCurrentValue(RangeBase.ValueProperty, Math.Clamp(value, slider.Minimum, slider.Maximum));
        return true;
    }

    static ListBoxItem? SelectItem(ListBox list, int index)
    {
        list.SetCurrentValue(Selector.SelectedIndexProperty, index);
        list.ScrollIntoView(list.Items[index]);
        // 仮想化でまだ生成されていない項目も、スクロール後に操作できるようにする。
        list.UpdateLayout();
        return list.ItemContainerGenerator.ContainerFromIndex(index) as ListBoxItem;
    }

    static Slider? FindSlider(DependencyObject parent)
    {
        if (parent is Slider slider) return slider;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
            if (FindSlider(VisualTreeHelper.GetChild(parent, i)) is { } child) return child;
        return null;
    }
}
