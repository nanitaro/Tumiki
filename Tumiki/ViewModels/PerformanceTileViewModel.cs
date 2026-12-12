// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Tumiki.Core.Graph;
using Tumiki.Core.Project;
using Tumiki.Resources;

namespace Tumiki.ViewModels;

/// <summary>区画 1 つ。種類ごとに、画面の部品 (DataTemplate) が決まる。</summary>
public abstract partial class PerformanceTileViewModel : ObservableObject, IDisposable
{
    /// <summary>1 列分の幅 (画面の単位)。</summary>
    public const double UnitWidth = 300;

    /// <summary>区画の間 (幅が 2 列以上のとき、間の分も足して、列がそろうようにする)。</summary>
    public const double Gap = 12;

    protected PerformanceTileViewModel(PerformanceViewModel owner, PerformanceTile tile)
    {
        Owner = owner;
        Tile = tile;
        RefreshTitle();
    }

    public PerformanceViewModel Owner { get; }

    public PerformanceTile Tile { get; }

    public Guid Id => Tile.Id;

    public int Span => PerformanceLayout.ClampSpan(Tile.Span);

    /// <summary>区画の幅 (画面の単位)。エディタの区画は、エディタが広ければ、それに合わせて広げる (はみ出さないように)。</summary>
    public virtual double Width => UnitWidth * Span + Gap * (Span - 1);

    internal void NotifySpanChanged()
    {
        OnPropertyChanged(nameof(Span));
        OnPropertyChanged(nameof(Width));
    }

    /// <summary>種類の名前 (編集モードで、題名の横に小さく出す)。</summary>
    public abstract string KindText { get; }

    /// <summary>題名の部分のツールチップ (編集モードでは、つかんでドラッグできることを案内する)。</summary>
    public virtual string HeaderToolTip => Strings.Performance_HeaderToolTip;

    [ObservableProperty]
    public partial string Title { get; set; } = "";

    /// <summary>今のパッチに、その区画が指すノードがあるか。なければ、灰色で理由を出す (区画は消さない。別のパッチに戻れば、また効く)。</summary>
    [ObservableProperty]
    public partial bool IsAvailable { get; set; } = true;

    /// <summary>ノードがないときなどの、理由と案内。</summary>
    [ObservableProperty]
    public partial string Message { get; set; } = "";

    protected NodeModel? Model => Owner.Session.Graph.FindNode(Tile.NodeId);

    string? _lastNodeName;

    /// <summary>
    /// ノードの名前。今のパッチにノードがないときは、最後に見えていた名前を使う (灰色の区画が、何の区画か分かるように)。
    /// 一度も見えていなければ、「(ノードがありません)」。
    /// </summary>
    protected string NodeName
    {
        get
        {
            if (Model?.Name is { } name) _lastNodeName = name;
            return _lastNodeName ?? Strings.Performance_NoNode;
        }
    }

    /// <summary>題名が空のときに使う文字 (ノードの名前など)。</summary>
    protected virtual string DefaultTitle => NodeName;

    protected void RefreshTitle()
    {
        var title = string.IsNullOrWhiteSpace(Tile.Title) ? DefaultTitle : Tile.Title!;
        if (Title != title) Title = title;
    }

    /// <summary>ノードがあるかを調べて、表示に反映する。なければ false。</summary>
    protected bool CheckAvailable()
    {
        var present = Model != null;
        if (IsAvailable != present) IsAvailable = present;
        if (!present) Message = Strings.Performance_NotInPatch;
        return present;
    }

    /// <summary>窓の更新ごとに呼ばれる。<paramref name="slow"/> は、約 260 ms ごと。</summary>
    public abstract void Poll(bool slow);

    public virtual void Dispose() { }

    // 編集モードの操作 (窓の ▲ ▼ ＜ ＞ ✕ ボタン)
    [RelayCommand]
    void Remove() => Owner.RemoveTile(this);

    [RelayCommand]
    void MoveUp() => Owner.MoveTile(this, -1);

    [RelayCommand]
    void MoveDown() => Owner.MoveTile(this, 1);

    [RelayCommand]
    void Wider() => Owner.ChangeSpan(this, 1);

    [RelayCommand]
    void Narrower() => Owner.ChangeSpan(this, -1);

    /// <summary>編集モードで、題名を入力欄から変える。</summary>
    public string EditableTitle
    {
        get => Tile.Title ?? "";
        set
        {
            Owner.RenameTile(this, value);
            RefreshTitle();
            OnPropertyChanged();
        }
    }
}

/// <summary>知らない種類の区画 (新しい版で作ったもの)。表示だけして、ファイルには残す。</summary>
public sealed class PerformanceUnknownTileViewModel(PerformanceViewModel owner, PerformanceTile tile) : PerformanceTileViewModel(owner, tile)
{
    public override string KindText => Strings.Performance_KindUnsupported;

    protected override string DefaultTitle => string.Format(Strings.Performance_UnsupportedTitle, Tile.Kind);

    public override void Poll(bool slow)
    {
        IsAvailable = false;
        Message = Strings.Performance_UnsupportedMessage;
    }
}
