// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;

namespace Tumiki.Views;

/// <summary>標準 Slider の通常操作を保ち、Shift を押している間だけドラッグの変化量を 1/10 にする。</summary>
public static class FineSliderDrag
{
    public static readonly DependencyProperty IsEnabledProperty = DependencyProperty.RegisterAttached("IsEnabled", typeof(bool), typeof(FineSliderDrag),
        new PropertyMetadata(false, OnIsEnabledChanged));
    public static bool GetIsEnabled(DependencyObject target) => (bool)target.GetValue(IsEnabledProperty);
    public static void SetIsEnabled(DependencyObject target, bool value) => target.SetValue(IsEnabledProperty, value);

    static readonly DependencyProperty StateProperty = DependencyProperty.RegisterAttached("State", typeof(DragState), typeof(FineSliderDrag));

    static void OnIsEnabledChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not Slider slider) return;
        if (slider.GetValue(StateProperty) is DragState previous) previous.Dispose();
        slider.ClearValue(StateProperty);
        if ((bool)e.NewValue)
            slider.SetValue(StateProperty, new DragState(slider, () => (Keyboard.Modifiers & ModifierKeys.Shift) != 0));
    }

    internal sealed class DragState : IDisposable
    {
        readonly Slider _slider;
        readonly Func<bool> _isFine;
        Thumb? _thumb;
        bool _wasFine;
        double _fineValue;

        public DragState(Slider slider, Func<bool> isFine)
        {
            _slider = slider;
            _isFine = isFine;
            slider.Loaded += OnLoaded;
            slider.Unloaded += OnUnloaded;
            slider.LayoutUpdated += OnLayoutUpdated;
            AttachThumb();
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
            _thumb.DragCompleted += OnDragCompleted;
        }

        void DetachThumb()
        {
            if (_thumb != null)
            {
                _thumb.DragStarted -= OnDragStarted;
                _thumb.DragDelta -= OnDragDelta;
                _thumb.DragCompleted -= OnDragCompleted;
                _thumb = null;
            }
            _wasFine = false;
        }

        void OnDragStarted(object sender, DragStartedEventArgs e) => _wasFine = false;
        void OnDragCompleted(object sender, DragCompletedEventArgs e) => _wasFine = false;

        void OnDragDelta(object sender, DragDeltaEventArgs e)
        {
            if (!_isFine())
            {
                // Shift を離したら、現在値から標準 Slider の処理で動かす。
                _wasFine = false;
                return;
            }
            if (_slider.Template.FindName("PART_Track", _slider) is not Track track) return;
            if (!_wasFine) _fineValue = _slider.Value;
            _wasFine = true;
            var delta = track.ValueFromDistance(e.HorizontalChange, e.VerticalChange) / 10;
            if (!double.IsFinite(delta)) return;
            // 段に届かない移動も累積する。連続値には丸めを加えない。
            _fineValue = Math.Clamp(_fineValue + delta, _slider.Minimum, _slider.Maximum);
            _slider.SetCurrentValue(RangeBase.ValueProperty, SnapToTick(_fineValue));
            e.Handled = true;
        }

        double SnapToTick(double value)
        {
            if (!_slider.IsSnapToTickEnabled) return value;
            double before = _slider.Minimum, after = _slider.Maximum;
            if (_slider.Ticks.Count > 0)
            {
                foreach (var tick in _slider.Ticks)
                {
                    if (tick <= value && tick > before) before = tick;
                    if (tick >= value && tick < after) after = tick;
                }
            }
            else if (_slider.TickFrequency > 0)
            {
                before += Math.Floor((value - before) / _slider.TickFrequency) * _slider.TickFrequency;
                after = Math.Min(before + _slider.TickFrequency, after);
            }
            return value - before < after - value ? before : after;
        }

        public void Dispose()
        {
            DetachThumb();
            _slider.Loaded -= OnLoaded;
            _slider.Unloaded -= OnUnloaded;
            _slider.LayoutUpdated -= OnLayoutUpdated;
        }
    }
}
