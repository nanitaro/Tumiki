// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

namespace Tumiki.Audio.Session;

/// <summary>元に戻せる編集の操作 1 つ分。</summary>
public interface IEditCommand
{
    /// <summary>メニューに出す操作の名前 (「ノードの追加」など)。</summary>
    string Label { get; }

    /// <summary>
    /// 取り消し・やり直しの前にエディタを閉じるノード。空なら閉じない。
    /// 対象を限定できない操作は null とし、安全のためすべて閉じる。
    /// </summary>
    IReadOnlyCollection<Guid>? EditorCloseTargets => null;

    void Undo(GraphSession session);

    void Redo(GraphSession session);

    /// <summary>直前の操作とまとめられるなら、自分に取り込んで true を返す (数値欄を続けて変えたときなど)。</summary>
    bool TryMerge(IEditCommand next) => false;
}
