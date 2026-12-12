// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using Tumiki.ViewModels;

namespace Tumiki.Views;

/// <summary>
/// 画面の鍵盤 (2 オクターブ)。マウスで押すと鳴り、離すと止まる (押したまま横に動かすと、音が移る)。
/// クリックしてフォーカスを持たせると、PC のキーボードでも弾ける (下の段 Z〜M と S D G H J、上の段 Q〜U と 2 3 5 6 7)。
/// DataContext は KeyboardSettingsViewModel。
/// </summary>
public sealed class KeyboardView : FrameworkElement
{
    const int Octaves = 2;
    const int WhiteKeys = 7 * Octaves;

    /// <summary>オクターブの中の白鍵の音 (C D E F G A B)。</summary>
    static readonly int[] s_whiteOffsets = [0, 2, 4, 5, 7, 9, 11];

    /// <summary>黒鍵の音と、左の白鍵の番号 (その右端に置く)。</summary>
    static readonly (int Offset, int LeftWhite)[] s_blackKeys = [(1, 0), (3, 1), (6, 3), (8, 4), (10, 5)];

    /// <summary>PC のキーボードの割り当て (キー → 左端の C からの半音の数)。</summary>
    static readonly Dictionary<Key, int> s_keyMap = new()
    {
        [Key.Z] = 0, [Key.S] = 1, [Key.X] = 2, [Key.D] = 3, [Key.C] = 4, [Key.V] = 5, [Key.G] = 6,
        [Key.B] = 7, [Key.H] = 8, [Key.N] = 9, [Key.J] = 10, [Key.M] = 11,
        [Key.Q] = 12, [Key.D2] = 13, [Key.W] = 14, [Key.D3] = 15, [Key.E] = 16, [Key.R] = 17, [Key.D5] = 18,
        [Key.T] = 19, [Key.D6] = 20, [Key.Y] = 21, [Key.D7] = 22, [Key.U] = 23,
    };

    static readonly Brush s_white = Freeze(new SolidColorBrush(Color.FromRgb(0xEE, 0xEE, 0xEE)));
    static readonly Brush s_black = Freeze(new SolidColorBrush(Color.FromRgb(0x22, 0x22, 0x22)));
    static readonly Brush s_pressed = Freeze(new SolidColorBrush(Color.FromRgb(0x4C, 0xC2, 0x7A)));
    static readonly Brush s_label = Freeze(new SolidColorBrush(Color.FromRgb(0x70, 0x70, 0x70)));
    static readonly Pen s_border = Freeze(new Pen(new SolidColorBrush(Color.FromRgb(0x55, 0x55, 0x55)), 1));
    static readonly Pen s_focus = Freeze(new Pen(new SolidColorBrush(Color.FromRgb(0x4C, 0xC2, 0x7A)), 2));

    int? _mouseNote;
    readonly Dictionary<Key, int> _heldKeys = [];
    KeyboardSettingsViewModel? _viewModel;

    public KeyboardView()
    {
        Focusable = true;
        FocusVisualStyle = null;
        Cursor = Cursors.Hand;
        DataContextChanged += (_, _) =>
        {
            if (_viewModel != null)
            {
                _viewModel.AllNotesOff();
                _viewModel.SoundingChanged -= OnSoundingChanged;
                _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
            }
            _viewModel = DataContext as KeyboardSettingsViewModel;
            if (_viewModel != null)
            {
                _viewModel.SoundingChanged += OnSoundingChanged;
                _viewModel.PropertyChanged += OnViewModelPropertyChanged;
            }
            InvalidateVisual();
        };
        // 設定欄から外れたら (別のノードを選んだなど)、鳴らしている音を止める
        Unloaded += (_, _) => _viewModel?.AllNotesOff();
    }

    static T Freeze<T>(T freezable) where T : Freezable
    {
        freezable.Freeze();
        return freezable;
    }

    void OnSoundingChanged(object? sender, EventArgs e) => InvalidateVisual();

    void OnViewModelPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(KeyboardSettingsViewModel.BaseNote))
        {
            // オクターブを変えたら、前の位置で押していた音は止める (離したときに、違う音のノートオフを送らないように)
            ReleaseAll();
            InvalidateVisual();
        }
    }

    int BaseNote => _viewModel?.BaseNote ?? 60;

    double WhiteWidth => ActualWidth / WhiteKeys;

    Rect WhiteRect(int index) => new(index * WhiteWidth, 0, WhiteWidth, ActualHeight);

    Rect BlackRect(int octave, int leftWhite)
    {
        var width = WhiteWidth * 0.6;
        return new Rect((octave * 7 + leftWhite + 1) * WhiteWidth - width / 2, 0, width, ActualHeight * 0.6);
    }

    protected override void OnRender(DrawingContext dc)
    {
        if (ActualWidth < 10 || ActualHeight < 10) return;
        var vm = _viewModel;
        for (int i = 0; i < WhiteKeys; i++)
        {
            var note = BaseNote + i / 7 * 12 + s_whiteOffsets[i % 7];
            var rect = WhiteRect(i);
            dc.DrawRectangle(vm?.IsSounding(note) == true ? s_pressed : s_white, s_border, rect);
            if (i % 7 == 0)
            {
                // C の鍵盤に音名を書く (どこを弾いているか分かるように)
                var text = new FormattedText($"C{note / 12 - 1}", System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                    new Typeface("Segoe UI"), 10, s_label, VisualTreeHelper.GetDpi(this).PixelsPerDip);
                dc.DrawText(text, new Point(rect.X + 2, rect.Bottom - 14));
            }
        }
        for (int octave = 0; octave < Octaves; octave++)
        {
            foreach (var (offset, leftWhite) in s_blackKeys)
            {
                var note = BaseNote + octave * 12 + offset;
                dc.DrawRectangle(vm?.IsSounding(note) == true ? s_pressed : s_black, s_border, BlackRect(octave, leftWhite));
            }
        }
        if (IsKeyboardFocused) dc.DrawRectangle(null, s_focus, new Rect(1, 1, ActualWidth - 2, ActualHeight - 2));
    }

    /// <summary>その位置の鍵盤の音 (黒鍵が上にあるので、先に調べる)。なければ null。</summary>
    int? NoteAt(Point p)
    {
        if (p.X < 0 || p.Y < 0 || p.X >= ActualWidth || p.Y >= ActualHeight) return null;
        for (int octave = 0; octave < Octaves; octave++)
            foreach (var (offset, leftWhite) in s_blackKeys)
                if (BlackRect(octave, leftWhite).Contains(p)) return BaseNote + octave * 12 + offset;
        var index = (int)(p.X / WhiteWidth);
        return BaseNote + index / 7 * 12 + s_whiteOffsets[index % 7];
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        Focus();
        CaptureMouse();
        MoveMouseNote(NoteAt(e.GetPosition(this)));
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (_mouseNote != null && e.LeftButton == MouseButtonState.Pressed) MoveMouseNote(NoteAt(e.GetPosition(this)));
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        MoveMouseNote(null);
        ReleaseMouseCapture();
        e.Handled = true;
    }

    protected override void OnLostMouseCapture(MouseEventArgs e) => MoveMouseNote(null);

    void MoveMouseNote(int? note)
    {
        if (note == _mouseNote) return;
        if (_mouseNote is { } old) _viewModel?.NoteOff(old);
        _mouseNote = note;
        if (note is { } now) _viewModel?.NoteOn(now);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        // 修飾キー付きのもの (Ctrl+Z など) は、窓の操作に回す
        if (Keyboard.Modifiers != ModifierKeys.None || !s_keyMap.TryGetValue(e.Key, out var offset)) return;
        e.Handled = true;
        if (e.IsRepeat || _heldKeys.ContainsKey(e.Key)) return;
        var note = BaseNote + offset;
        _heldKeys[e.Key] = note;
        _viewModel?.NoteOn(note);
    }

    protected override void OnKeyUp(KeyEventArgs e)
    {
        if (!_heldKeys.Remove(e.Key, out var note)) return;
        e.Handled = true;
        _viewModel?.NoteOff(note);
    }

    protected override void OnGotKeyboardFocus(KeyboardFocusChangedEventArgs e) => InvalidateVisual();

    protected override void OnLostKeyboardFocus(KeyboardFocusChangedEventArgs e)
    {
        // フォーカスが外れると、キーを離したことが届かないので、押していた音を止める
        ReleaseAll();
        InvalidateVisual();
    }

    void ReleaseAll()
    {
        MoveMouseNote(null);
        foreach (var note in _heldKeys.Values) _viewModel?.NoteOff(note);
        _heldKeys.Clear();
    }
}
