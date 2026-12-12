// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Tumiki.Core.Project;
using Tumiki.Plugins;
using Tumiki.Resources;

namespace Tumiki.ViewModels;

/// <summary>表示スケールの選択肢 1 つ (<see cref="EditorScale"/> の値と、画面に出す文字)。</summary>
public sealed record EditorScaleChoice(string Mode, string Label)
{
    public override string ToString() => Label;
}

/// <summary>プラグインのエディタを、区画に埋め込む (本体の中で動くプラグインだけ。別プロセスのプラグインは、別窓で開くボタンにする)。</summary>
public sealed partial class PerformanceEditorTileViewModel(PerformanceViewModel owner, PerformanceTile tile) : PerformanceTileViewModel(owner, tile)
{
    EmbeddedPluginEditor? _embedding;
    IPluginNode? _choicesNode;

    /// <summary>表示スケールの選択肢 (通常のエディタ窓のシステムメニューと同じ。VST3 だけ、固定の倍率も選べる)。題名の右クリックのメニューに出す。</summary>
    public IReadOnlyList<EditorScaleChoice> ScaleChoices { get; private set; } = [];

    /// <summary>表示スケールを選べるか (本体の中のプラグインだけ。別プロセスのプラグインは、ここに埋め込まない)。</summary>
    public bool CanChangeScale => ScaleChoices.Count > 0 && !IsRemote;

    public override string HeaderToolTip => CanChangeScale
        ? base.HeaderToolTip + Strings.Performance_ScaleHint
        : base.HeaderToolTip;

    partial void OnIsRemoteChanged(bool value) => OnPropertyChanged(nameof(CanChangeScale));

    /// <summary>いまの表示スケール (通常のエディタ窓で変えた分も含めて、設定から読む)。</summary>
    public string? CurrentScaleMode => _choicesNode is { } node ? Owner.Main.Editors.GetScaleMode(node) : null;

    /// <summary>
    /// 表示スケールを変える。そのプラグインの設定として覚えて (通常のエディタ窓と共有)、エディタを作り直す
    /// (倍率は開く前に伝えないと効かないプラグインが多いので、変えたときだけ作り直す)。
    /// </summary>
    public void SelectScale(EditorScaleChoice choice)
    {
        if (_choicesNode is not { } node || choice.Mode == CurrentScaleMode) return;
        Owner.Main.Editors.SetScaleMode(node, choice.Mode);
        ReleaseEditor();
        Poll(slow: true);   // すぐ、新しい倍率で埋め込み直す
    }

    /// <summary>プラグインに合わせて、表示スケールの選択肢を作る (プラグインが変わったときだけ)。</summary>
    void RefreshScaleChoices(IPluginNode node)
    {
        if (!ReferenceEquals(node, _choicesNode))
        {
            _choicesNode = node;
            var canSend = node.CanSendEditorScale;
            var modes = new List<string> { EditorScale.Auto };
            if (canSend) modes.AddRange(EditorScale.FixedScales.Select(EditorScale.FromFixed));
            modes.Add(EditorScale.System);
            ScaleChoices = [.. modes.Select(m => new EditorScaleChoice(m, EditorScale.Label(m, canSend)))];
            OnPropertyChanged(nameof(CanChangeScale));
            OnPropertyChanged(nameof(HeaderToolTip));
        }
    }

    public override string KindText => Strings.Performance_KindEditor;

    // 枠の余白 (左右 12 ずつ) と縁の分を足して、エディタが区画からはみ出さないようにする
    public override double Width => Math.Max(base.Width, _embedding is { } embedding ? embedding.Host.Width + 26 : 0);

    /// <summary>区画に埋め込んだエディタ (HwndHost)。埋め込んでいないときは null。</summary>
    [ObservableProperty]
    public partial object? HostContent { get; set; }

    /// <summary>別プロセスのプラグイン (埋め込めない)。「別窓で開く」を出す。</summary>
    [ObservableProperty]
    public partial bool IsRemote { get; set; }

    [RelayCommand]
    void OpenSeparate()
    {
        if (Owner.Session.GetNode(Tile.NodeId) is not IPluginNode node) return;
        Message = Owner.Main.Editors.Open(Tile.NodeId, node) ?? "";
    }

    public override void Poll(bool slow)
    {
        // VST2 のエディタは、画面スレッドから定期的に呼ばれないと動かない (VST3 では何もしない)
        _embedding?.Idle();
        if (!slow) return;

        RefreshTitle();
        if (!CheckAvailable())
        {
            ReleaseEditor();
            return;
        }
        if (Owner.Session.GetNode(Tile.NodeId) is not IPluginNode node)
        {
            ReleaseEditor();
            IsAvailable = false;
            Message = Strings.Performance_NotPlugin;
            return;
        }
        IsRemote = node is IRemoteEditorNode;
        if (IsRemote)
        {
            ReleaseEditor();
            Message = Strings.Performance_BridgedEditor;
            return;
        }
        RefreshScaleChoices(node);
        // ノードが作り直された (差し替えなど)。古いエディタは外して、新しいノードで作り直す
        if (!ReferenceEquals(node, _embedding?.Node)) ReleaseEditor();
        if (_embedding != null) return;

        if (!node.IsLoaded)
        {
            Message = Strings.Performance_PluginLoading;
            return;
        }
        if (Owner.Main.Editors.IsWindowOpen(Tile.NodeId))
        {
            Message = Strings.Performance_OpenElsewhere;
            return;
        }
        if (Owner.Main.Editors.Embed(Tile.NodeId, node, Owner.Dpi) is not { } embedded)
        {
            Message = node.HasEditor ? Strings.Performance_EditorFailed : Strings.Common_NoEditor;
            return;
        }
        _embedding = new EmbeddedPluginEditor(Owner.Main.Editors, Tile.NodeId, node, embedded.Editor, embedded.Host, embedded.PixelScale);
        _embedding.SizeChanged += OnEditorSizeChanged;
        OnPropertyChanged(nameof(Width));
        Message = "";
        HostContent = _embedding.Host;
    }

    void OnEditorSizeChanged(object? sender, EventArgs e) => OnPropertyChanged(nameof(Width));

    /// <summary>画面の木から外してからエディタを返す。次の更新で、また埋め込める。</summary>
    public void ReleaseEditor()
    {
        if (_embedding is not { } embedding) return;
        _embedding = null;
        embedding.SizeChanged -= OnEditorSizeChanged;
        OnPropertyChanged(nameof(Width));
        HostContent = null;
        embedding.Dispose();
    }

    public override void Dispose() => ReleaseEditor();
}
