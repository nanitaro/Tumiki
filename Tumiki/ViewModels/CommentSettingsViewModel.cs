// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using CommunityToolkit.Mvvm.ComponentModel;
using Tumiki.Audio.Nodes;
using Tumiki.Audio.Session;
using Tumiki.Core.Graph;
using Tumiki.Resources;

namespace Tumiki.ViewModels;

/// <summary>コメント / 枠の設定欄: 文、色、大きさ。</summary>
public sealed partial class CommentSettingsViewModel : NodeSettingsViewModel
{
    public CommentSettingsViewModel(GraphSession session, NodeModel model, Action<Guid> onUpdated) : base(session, model, onUpdated)
    {
        Load(() =>
        {
            Note = CommentNode.NoteOf(Current);
            SelectedColor = Colors.First(c => c.Api == CommentNode.ColorOf(Current));
            var (width, height) = CommentNode.SizeOf(Current);
            Width = width;
            Height = height;
        });
    }

    public IReadOnlyList<ApiItem<string>> Colors { get; } =
    [
        new("blue", Strings.Settings_Comment_Blue), new("green", Strings.Settings_Comment_Green), new("yellow", Strings.Settings_Comment_Yellow), new("red", Strings.Settings_Comment_Red), new("gray", Strings.Settings_Comment_Gray),
    ];

    [ObservableProperty]
    public partial string Note { get; set; } = "";

    [ObservableProperty]
    public partial ApiItem<string> SelectedColor { get; set; } = null!;

    [ObservableProperty]
    public partial double Width { get; set; }

    [ObservableProperty]
    public partial double Height { get; set; }

    partial void OnNoteChanged(string value) => Commit(s => s["note"] = value);

    partial void OnSelectedColorChanged(ApiItem<string> value)
    {
        if (value != null) Commit(s => s["color"] = value.Api);
    }

    // 幅と高さは、1 回の変更で 2 つ書く必要はない (片方ずつ変える)。下限より小さい値は、下限にする
    partial void OnWidthChanged(double value) => Commit(s => s["width"] = Math.Round(Math.Max(CommentNode.MinWidth, value)));

    partial void OnHeightChanged(double value) => Commit(s => s["height"] = Math.Round(Math.Max(CommentNode.MinHeight, value)));
}
