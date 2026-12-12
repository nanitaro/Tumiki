// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Windows;
using System.Windows.Controls;
using Tumiki.ViewModels;

namespace Tumiki;

/// <summary>キャンバスに出すノードの見た目を選ぶ: コメント / 枠は枠 (GroupingNode)、ほかはふつうのノード。</summary>
public sealed class NodeTemplateSelector : DataTemplateSelector
{
    public DataTemplate? Normal { get; set; }

    public DataTemplate? Comment { get; set; }

    public override DataTemplate? SelectTemplate(object? item, DependencyObject container) =>
        item is NodeViewModel { IsComment: true } ? Comment : Normal;
}
