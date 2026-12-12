// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Tumiki.ViewModels;

/// <summary>セットリストの 1 行 (パッチ 1 つ)。</summary>
public sealed partial class SetlistItemViewModel : ObservableObject
{
    readonly SetlistViewModel _owner;

    public SetlistItemViewModel(SetlistViewModel owner, int index, string name, string note, bool isCurrent, bool canMoveUp, bool canMoveDown, bool showProgram)
    {
        _owner = owner;
        ShowProgram = showProgram;
        Index = index;
        Name = name;
        Note = note;
        IsCurrent = isCurrent;
        CanMoveUp = canMoveUp;
        CanMoveDown = canMoveDown;
        NoteEdited = owner.OnNoteEdited; // 最初の値を入れたあとに結ぶ (読み込みで、書き戻しが起きないように)
    }

    /// <summary>0 から数えた、パッチの番号 (MIDI のプログラムチェンジの番号と同じ)。</summary>
    public int Index { get; }

    /// <summary>画面に出す番号 (1 から)。</summary>
    public int Number => Index + 1;

    /// <summary>MIDI のプログラムチェンジの番号として、小さく出す文字。</summary>
    public string ProgramText => $"PC {Index}";

    /// <summary>「PC n」を出すか。「MIDI でパッチを切り替える」が入っているときだけ (切り替えに使わないのに出ていると、紛らわしいため)。</summary>
    [ObservableProperty]
    public partial bool ShowProgram { get; set; }

    public string Name { get; }

    public bool IsCurrent { get; }

    public bool CanMoveUp { get; }

    public bool CanMoveDown { get; }

    Action<SetlistItemViewModel>? NoteEdited { get; }

    /// <summary>曲ごとのメモ。確定 (フォーカスが外れたとき) で、パッチに書く。</summary>
    [ObservableProperty]
    public partial string Note { get; set; }

    partial void OnNoteChanged(string value) => NoteEdited?.Invoke(this);

    [RelayCommand]
    void Select() => _owner.Go(this);

    [RelayCommand]
    void MoveUp() => _owner.Move(this, -1);

    [RelayCommand]
    void MoveDown() => _owner.Move(this, 1);
}

/// <summary>
/// セットリストの窓。パッチを曲順に並べ、大きなボタンやキーで切り替える。切り替えの中身 (フェード、ノードの使い回し) は、
/// メイン画面と同じ経路 (<see cref="MainViewModel.GoToPatch"/>) に任せる。
/// </summary>
public sealed partial class SetlistViewModel : ObservableObject, IDisposable
{
    readonly MainViewModel _main;
    bool _reloading;

    public SetlistViewModel(MainViewModel main)
    {
        _main = main;
        _main.PatchesSynced += OnPatchesSynced;
        Reload();
    }

    public ObservableCollection<SetlistItemViewModel> Items { get; } = [];

    int _lastCurrent = -1;

    /// <summary>今のパッチの番号が変わった (最初の読み込みも含む)。窓が、その行が見える位置へ、一覧をスクロールする。</summary>
    public event EventHandler<int>? CurrentChanged;

    /// <summary>今のパッチの番号 (パッチがなければ -1)。</summary>
    public int CurrentIndex => _main.CurrentPatchIndex;

    public bool HasPatches => Items.Count > 0;

    /// <summary>「MIDI でパッチを切り替える」が入っているか。入っているときだけ、「PC n」と、その説明を出す。</summary>
    public bool ShowProgramNumbers => _main.PatchMidiSwitchEnabled;

    /// <summary>今のパッチの名前 (大きく出す)。</summary>
    [ObservableProperty]
    public partial string CurrentName { get; set; } = "";

    /// <summary>「2 / 5」のような、今の位置。</summary>
    [ObservableProperty]
    public partial string PositionText { get; set; } = "";

    /// <summary>誤操作防止。入れると、ボタンとキーでは切り替わらない (MIDI / OSC は効く)。保存しない。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEditable))]
    [NotifyCanExecuteChangedFor(nameof(NextCommand), nameof(PreviousCommand))]
    public partial bool IsLocked { get; set; }

    public bool IsEditable => !IsLocked;

    [ObservableProperty]
    public partial bool AlwaysOnTop { get; set; }

    /// <summary>「次へ / 前へ」が端に来たとき、反対の端へ回るか (プロジェクトに保存する)。</summary>
    public bool WrapAround
    {
        get => _main.PatchWrapAround;
        set
        {
            if (_main.PatchWrapAround == value) return;
            _main.PatchWrapAround = value;
            OnPropertyChanged();
        }
    }

    [RelayCommand(CanExecute = nameof(CanStep))]
    void Next() => _main.StepPatch(1);

    [RelayCommand(CanExecute = nameof(CanStep))]
    void Previous() => _main.StepPatch(-1);

    bool CanStep() => !IsLocked && HasPatches;

    /// <summary>番号キー用 (1 から数える)。ロック中・範囲の外は何もしない。</summary>
    public void GoToNumber(int number)
    {
        if (IsLocked || number < 1 || number > Items.Count) return;
        _main.GoToPatch(number - 1);
    }

    internal void Go(SetlistItemViewModel item)
    {
        if (!IsLocked) _main.GoToPatch(item.Index);
    }

    internal void Move(SetlistItemViewModel item, int delta)
    {
        if (IsLocked) return;
        _main.MovePatch(item.Index, item.Index + delta);
    }

    internal void OnNoteEdited(SetlistItemViewModel item)
    {
        if (_reloading || IsLocked) return;
        _main.SetPatchNote(item.Index, item.Note);
    }

    /// <summary>ほかの窓で変わった項目 (端の動き) を、読み直す。窓が前面に来たときに呼ぶ。</summary>
    public void RefreshSettings()
    {
        OnPropertyChanged(nameof(WrapAround));
        // 「MIDI 切替…」の窓で、チェックを変えたかもしれない
        OnPropertyChanged(nameof(ShowProgramNumbers));
        foreach (var item in Items) item.ShowProgram = ShowProgramNumbers;
    }

    void OnPatchesSynced(object? sender, EventArgs e) => Reload();

    void Reload()
    {
        _reloading = true;
        try
        {
            var patches = _main.PatchList;
            var current = _main.CurrentPatchIndex;
            Items.Clear();
            for (var i = 0; i < patches.Count; i++)
                Items.Add(new SetlistItemViewModel(this, i, patches[i].Name, patches[i].Note, i == current, i > 0, i < patches.Count - 1, ShowProgramNumbers));
            CurrentName = current >= 0 && current < patches.Count ? patches[current].Name : "";
            PositionText = current >= 0 ? $"{current + 1} / {patches.Count}" : "";
        }
        finally
        {
            _reloading = false;
        }
        OnPropertyChanged(nameof(HasPatches));
        OnPropertyChanged(nameof(WrapAround));
        OnPropertyChanged(nameof(ShowProgramNumbers));
        // 今のパッチが変わったときだけ、追従させる (現在でない行を並べ替えている間に、現在の行へ引き戻さないため)
        var now = _main.CurrentPatchIndex;
        if (now != _lastCurrent)
        {
            _lastCurrent = now;
            if (now >= 0) CurrentChanged?.Invoke(this, now);
        }
        NextCommand.NotifyCanExecuteChanged();
        PreviousCommand.NotifyCanExecuteChanged();
    }

    public void Dispose() => _main.PatchesSynced -= OnPatchesSynced;
}