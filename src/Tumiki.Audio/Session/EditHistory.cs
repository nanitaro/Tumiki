// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

namespace Tumiki.Audio.Session;

/// <summary>
/// 編集の履歴。画面スレッドから使う。
/// 操作は、画面の側で実行してから <see cref="Push"/> で積むか、<see cref="Execute"/> で実行と同時に積む。
/// グラフの中身を丸ごと替える操作 (開く、新規、パッチの切り替え) では、指しているノードがなくなるので <see cref="Clear"/> で消す。
/// </summary>
public sealed class EditHistory
{
    sealed record Entry(IEditCommand Command, long Serial);

    readonly List<Entry> _undo = [];
    readonly List<Entry> _redo = [];
    long _nextSerial = 1;
    long _savedSerial;

    /// <summary>覚えておく操作の数。古いものから捨てる。</summary>
    public int Capacity { get; init; } = 200;

    public bool CanUndo => _undo.Count > 0;

    public bool CanRedo => _redo.Count > 0;

    /// <summary>次に元に戻す操作。</summary>
    public IEditCommand? NextUndo => _undo.Count > 0 ? _undo[^1].Command : null;

    /// <summary>次にやり直す操作。</summary>
    public IEditCommand? NextRedo => _redo.Count > 0 ? _redo[^1].Command : null;

    /// <summary>
    /// 保存したとき (<see cref="MarkSaved"/>) から、グラフが変わったか。元に戻して保存したときと同じ状態に戻ると false になる。
    /// プラグインの画面での変更など、履歴に積まない変更は含まない。
    /// </summary>
    public bool IsModified => CurrentSerial != _savedSerial;

    /// <summary>何か変わるたびに増える数 (自動保存が、前回から変わったかを知るため)。</summary>
    public long ChangeCount { get; private set; }

    long CurrentSerial => _undo.Count > 0 ? _undo[^1].Serial : 0;

    /// <summary>履歴が変わった (メニューの表示を更新するため)。</summary>
    public event EventHandler? Changed;

    /// <summary>操作を実行して、履歴に積む。</summary>
    public void Execute(IEditCommand command, GraphSession session)
    {
        command.Redo(session);
        Push(command);
    }

    /// <summary>実行済みの操作を、履歴に積む。</summary>
    public void Push(IEditCommand command)
    {
        _redo.Clear();
        // まとめた結果は、もとの操作とは別の状態なので、新しい番号にする (保存した状態と区別するため)
        if (_undo.Count > 0 && _undo[^1].Command.TryMerge(command))
            _undo[^1] = _undo[^1] with { Serial = _nextSerial++ };
        else
            _undo.Add(new Entry(command, _nextSerial++));
        if (_undo.Count > Capacity) _undo.RemoveAt(0);
        OnChanged();
    }

    /// <summary>直前の操作を元に戻す。失敗したら (例外)、履歴はそのまま残す。</summary>
    public bool Undo(GraphSession session)
    {
        if (_undo.Count == 0) return false;
        var entry = _undo[^1];
        entry.Command.Undo(session);
        _undo.RemoveAt(_undo.Count - 1);
        _redo.Add(entry);
        OnChanged();
        return true;
    }

    public bool Redo(GraphSession session)
    {
        if (_redo.Count == 0) return false;
        var entry = _redo[^1];
        entry.Command.Redo(session);
        _redo.RemoveAt(_redo.Count - 1);
        _undo.Add(entry);
        OnChanged();
        return true;
    }

    /// <summary>履歴を消して、今の状態を「保存済み」とみなす。</summary>
    public void Clear()
    {
        _undo.Clear();
        _redo.Clear();
        _savedSerial = 0;
        OnChanged();
    }

    /// <summary>今の状態を保存した。</summary>
    public void MarkSaved()
    {
        _savedSerial = CurrentSerial;
        OnChanged();
    }

    /// <summary>履歴に積まない変更 (プラグインの状態の読み込みなど) をしたので、保存されていない状態にする。</summary>
    public void MarkModified()
    {
        _savedSerial = -1;
        OnChanged();
    }

    void OnChanged()
    {
        ChangeCount++;
        Changed?.Invoke(this, EventArgs.Empty);
    }
}
