// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using CommunityToolkit.Mvvm.ComponentModel;

namespace Tumiki.ViewModels;

/// <summary>チャンネルごとのプログラムの状態の 1 行。</summary>
public sealed partial class ChannelProgramRow(int channel) : ObservableObject
{
    public int Channel { get; } = channel;

    [ObservableProperty]
    public partial string Text { get; set; } = "";

    /// <summary>プログラムチェンジを受け取ったことがあるか (チャンネル 1 は常に表示する)。</summary>
    [ObservableProperty]
    public partial bool IsVisible { get; set; } = channel == 1;
}
