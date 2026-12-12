// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Tumiki.Resources;

namespace Tumiki.Views;

/// <summary>標準 Slider の見た目を保ったまま、操作の刻みと数値編集を追加する。</summary>
public static class NumericSlider
{
    public static readonly DependencyProperty StepProperty = DependencyProperty.RegisterAttached("Step", typeof(double), typeof(NumericSlider),
        new PropertyMetadata(0d, OnStepChanged), v => v is double d && double.IsFinite(d) && d >= 0);
    public static double GetStep(DependencyObject target) => (double)target.GetValue(StepProperty);
    public static void SetStep(DependencyObject target, double value) => target.SetValue(StepProperty, value);

    public static readonly DependencyProperty EditorTargetProperty = DependencyProperty.RegisterAttached("EditorTarget", typeof(Slider), typeof(NumericSlider),
        new PropertyMetadata(null, OnEditorTargetChanged));
    public static Slider? GetEditorTarget(DependencyObject target) => (Slider?)target.GetValue(EditorTargetProperty);
    public static void SetEditorTarget(DependencyObject target, Slider? value) => target.SetValue(EditorTargetProperty, value);

    // 元から入力欄がある遅延設定では、その入力欄をそのまま利用する。
    public static readonly DependencyProperty InputTargetProperty = DependencyProperty.RegisterAttached("InputTarget", typeof(Slider), typeof(NumericSlider),
        new PropertyMetadata(null, OnInputTargetChanged));
    public static Slider? GetInputTarget(DependencyObject target) => (Slider?)target.GetValue(InputTargetProperty);
    public static void SetInputTarget(DependencyObject target, Slider? value) => target.SetValue(InputTargetProperty, value);

    static readonly DependencyProperty StateProperty = DependencyProperty.RegisterAttached("State", typeof(SliderState), typeof(NumericSlider));
    static readonly DependencyProperty EditorProperty = DependencyProperty.RegisterAttached("Editor", typeof(ValueEditor), typeof(NumericSlider));
    static readonly DependencyProperty PopupProperty = DependencyProperty.RegisterAttached("Popup", typeof(Popup), typeof(NumericSlider));

    static void OnStepChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not Slider slider) return;
        if (slider.GetValue(StateProperty) is SliderState previous) previous.Detach();
        slider.ClearValue(StateProperty);
        if ((double)e.NewValue > 0) slider.SetValue(StateProperty, new SliderState(slider));
    }

    static void OnEditorTargetChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not TextBlock label) return;
        label.MouseLeftButtonUp -= OpenEditor;
        label.PreviewKeyDown -= OpenEditorFromKey;
        if (e.NewValue is not Slider) return;
        label.MouseLeftButtonUp += OpenEditor;
        label.PreviewKeyDown += OpenEditorFromKey;
        label.Focusable = true;
        label.ToolTip = Strings.Slider_LabelToolTip;
    }

    static void OpenEditor(object sender, MouseButtonEventArgs e)
    {
        ShowEditor((TextBlock)sender);
        e.Handled = true;
    }

    static void OpenEditorFromKey(object sender, KeyEventArgs e)
    {
        if (e.Key is not (Key.Enter or Key.F2)) return;
        ShowEditor((TextBlock)sender);
        e.Handled = true;
    }

    static void ShowEditor(TextBlock label)
    {
        if (GetEditorTarget(label) is not Slider slider || !slider.IsVisible || !slider.IsEnabled) return;
        if (label.GetValue(PopupProperty) is Popup active && active.IsOpen) return;
        var input = new TextBox { MinWidth = 100 };
        var editor = new ValueEditor(slider, input);
        var popup = new Popup { PlacementTarget = label, Placement = PlacementMode.Bottom, StaysOpen = false,
            Child = input };
        editor.Finished += () => popup.IsOpen = false;
        popup.Opened += (_, _) => { input.Focus(); input.SelectAll(); };
        RoutedEventHandler unloaded = (_, _) => popup.IsOpen = false;
        label.Unloaded += unloaded;
        popup.Closed += (_, _) =>
        {
            editor.Commit();
            editor.Detach();
            label.Unloaded -= unloaded;
            label.ClearValue(PopupProperty);
        };
        label.SetValue(PopupProperty, popup);
        popup.IsOpen = true;
    }

    static void OnInputTargetChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not TextBox input) return;
        if (input.GetValue(EditorProperty) is ValueEditor previous) previous.Detach();
        input.ClearValue(EditorProperty);
        if (e.NewValue is Slider slider) input.SetValue(EditorProperty, new ValueEditor(slider, input));
    }

    sealed class SliderState
    {
        readonly Slider _slider;
        readonly List<CommandBinding> _commands = [];
        Thumb? _thumb;
        double _dragValue;
        double Step => GetStep(_slider);

        public SliderState(Slider slider)
        {
            _slider = slider;
            slider.SetCurrentValue(RangeBase.SmallChangeProperty, Step);
            slider.SetCurrentValue(RangeBase.LargeChangeProperty, Step * 10);
            slider.ToolTip = Strings.Slider_ToolTip;
            Bind(Slider.IncreaseSmall, () => Move(1));
            Bind(Slider.DecreaseSmall, () => Move(-1));
            Bind(Slider.IncreaseLarge, () => MoveLarge(1));
            Bind(Slider.DecreaseLarge, () => MoveLarge(-1));
            Bind(Slider.MinimizeValue, () => Apply(slider.Minimum));
            Bind(Slider.MaximizeValue, () => Apply(slider.Maximum));
            slider.Loaded += OnLoaded;
            slider.Unloaded += OnUnloaded;
            // テーマ変更でテンプレートが作り直された場合も、現在の Thumb を利用する。
            slider.LayoutUpdated += OnLayoutUpdated;
            AttachThumb();
        }

        void Bind(RoutedCommand command, Action action)
        {
            var binding = new CommandBinding(command, (_, e) => { action(); e.Handled = true; },
                (_, e) => { e.CanExecute = _slider.IsEnabled; e.Handled = true; });
            _commands.Add(binding);
            _slider.CommandBindings.Add(binding);
        }

        void OnLoaded(object sender, RoutedEventArgs e) => AttachThumb();
        void OnUnloaded(object sender, RoutedEventArgs e) => DetachThumb();
        void OnLayoutUpdated(object? sender, EventArgs e) => AttachThumb();

        void AttachThumb()
        {
            var thumb = (_slider.Template?.FindName("PART_Track", _slider) as Track)?.Thumb;
            if (ReferenceEquals(_thumb, thumb)) return;
            DetachThumb();
            _thumb = thumb;
            if (_thumb == null) return;
            _thumb.DragStarted += OnDragStarted;
            _thumb.DragDelta += OnDragDelta;
        }

        void DetachThumb()
        {
            if (_thumb == null) return;
            _thumb.DragStarted -= OnDragStarted;
            _thumb.DragDelta -= OnDragDelta;
            _thumb = null;
        }

        void OnDragStarted(object sender, DragStartedEventArgs e) => _dragValue = _slider.Value;

        void OnDragDelta(object sender, DragDeltaEventArgs e)
        {
            if (_slider.Template.FindName("PART_Track", _slider) is not Track track) return;
            var delta = (Keyboard.Modifiers & ModifierKeys.Shift) != 0
                ? e.HorizontalChange * Step / 4
                : track.ValueFromDistance(e.HorizontalChange, e.VerticalChange);
            _dragValue = Math.Clamp(_dragValue + delta, _slider.Minimum, _slider.Maximum);
            Apply(SliderValueMath.Snap(_dragValue, Step, _slider.Minimum, _slider.Maximum));
            // Thumb で処理し、Slider の既定ドラッグ処理へは渡さない。
            e.Handled = true;
        }

        void Apply(double value) => _slider.SetCurrentValue(RangeBase.ValueProperty, value);
        void Move(int direction) => Apply(SliderValueMath.Next(_slider.Value, Step, _slider.Minimum, _slider.Maximum, direction));
        void MoveLarge(int direction) => Apply(SliderValueMath.Snap(_slider.Value + direction * Step * 10, Step, _slider.Minimum, _slider.Maximum));

        public void Detach()
        {
            DetachThumb();
            _slider.Loaded -= OnLoaded;
            _slider.Unloaded -= OnUnloaded;
            _slider.LayoutUpdated -= OnLayoutUpdated;
            foreach (var command in _commands) _slider.CommandBindings.Remove(command);
        }
    }

    /// <summary>ポップアップと既存入力欄で共用する数値編集。未編集の値は丸めない。</summary>
    internal sealed class ValueEditor
    {
        readonly Slider _slider;
        readonly TextBox _input;
        bool _refreshing;
        bool _dirty;
        public event Action? Finished;

        public ValueEditor(Slider slider, TextBox input)
        {
            _slider = slider;
            _input = input;
            input.TextChanged += OnTextChanged;
            input.LostKeyboardFocus += OnLostFocus;
            input.PreviewKeyDown += OnKeyDown;
            slider.ValueChanged += OnValueChanged;
            Refresh();
        }

        void OnTextChanged(object sender, TextChangedEventArgs e) { if (!_refreshing) _dirty = true; }
        void OnLostFocus(object sender, KeyboardFocusChangedEventArgs e) => Commit();
        void OnValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (!_input.IsKeyboardFocusWithin) Refresh();
        }

        void OnKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
            {
                if (Commit()) Finished?.Invoke();
                e.Handled = true;
            }
            else if (e.Key == Key.Escape)
            {
                Refresh();
                Finished?.Invoke();
                e.Handled = true;
            }
        }

        void Refresh()
        {
            _refreshing = true;
            _input.Text = _slider.Value.ToString("0.##########", CultureInfo.CurrentCulture);
            _refreshing = false;
            _dirty = false;
            _input.ClearValue(Border.BorderBrushProperty);
            _input.ToolTip = Strings.Slider_InputToolTip;
        }

        public bool Commit()
        {
            if (!_dirty) return true;
            var step = GetStep(_slider);
            if (!double.TryParse(_input.Text, NumberStyles.Float, CultureInfo.CurrentCulture, out var value)
                || !double.IsFinite(value) || value < _slider.Minimum - step * 1e-6 || value > _slider.Maximum + step * 1e-6)
            {
                _input.BorderBrush = Brushes.IndianRed;
                _input.ToolTip = string.Format(Strings.Slider_RangeToolTip, _slider.Minimum, _slider.Maximum);
                return false;
            }
            _slider.SetCurrentValue(RangeBase.ValueProperty, SliderValueMath.Snap(value, step, _slider.Minimum, _slider.Maximum));
            Refresh();
            return true;
        }

        public void Detach()
        {
            _input.TextChanged -= OnTextChanged;
            _input.LostKeyboardFocus -= OnLostFocus;
            _input.PreviewKeyDown -= OnKeyDown;
            _slider.ValueChanged -= OnValueChanged;
        }
    }
}
