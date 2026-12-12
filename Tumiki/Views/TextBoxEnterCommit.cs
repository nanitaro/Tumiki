// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;

namespace Tumiki.Views;

/// <summary>
/// テキストボックスの値を、欄から抜けたときだけでなく、Enter でも反映する。
/// 欄ごとに書かなくて済むよう、アプリのすべての TextBox にクラスハンドラーで効かせる
/// (暗黙のスタイルだと、テーマの TextBox のスタイルを上書きし、窓の Resources で打ち消されることもあるため)。
/// 複数行の欄は、Enter で反映し、Shift+Enter で改行する。
/// </summary>
static class TextBoxEnterCommit
{
    /// <summary>アプリの起動時に 1 回だけ呼ぶ (窓を作る前)。</summary>
    public static void Register() =>
        EventManager.RegisterClassHandler(typeof(TextBox), UIElement.PreviewKeyDownEvent, new KeyEventHandler(OnPreviewKeyDown));

    static void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        // IME の変換の確定は Key.ImeProcessed で来るので、ここには来ない (確定の Enter では反映しない)
        if (e.Key != Key.Enter || sender is not TextBox box || box.IsReadOnly) return;
        if ((Keyboard.Modifiers & (ModifierKeys.Control | ModifierKeys.Alt)) != 0) return;

        // バインドのない欄 (名前の入力の窓など) や、打つたびに反映する欄 (検索欄など) は、
        // それぞれの Enter の処理に任せる
        var expression = BindingOperations.GetBindingExpression(box, TextBox.TextProperty);
        if (expression is null) return;
        var trigger = expression.ParentBinding.UpdateSourceTrigger;
        if (trigger is not (UpdateSourceTrigger.Default or UpdateSourceTrigger.LostFocus)) return;

        if (box.AcceptsReturn && (Keyboard.Modifiers & ModifierKeys.Shift) != 0) return;

        // 反映の中身は、欄から抜けたときと同じ (検証や丸め、変換できない値の赤枠も)
        expression.UpdateSource();
        box.SelectAll();

        // 1 行の欄では、Enter を止めない。ダイアログの OK (IsDefault) が Enter で押されるのを残すため
        // (先に反映しているので、打った値で OK になる)。複数行の欄では、改行を入れさせない
        if (box.AcceptsReturn) e.Handled = true;
    }
}
