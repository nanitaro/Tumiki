// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using CommunityToolkit.Mvvm.Input;
using Tumiki.Audio.Session;
using Tumiki.Core.Graph;
using Tumiki.Plugins;

namespace Tumiki.ViewModels;

/// <summary>読み込まないことにしたプラグインのノードの設定欄: 理由と、解除 (許可) のボタン。</summary>
public sealed partial class BlockedPluginSettingsViewModel : NodeSettingsViewModel
{
    readonly GraphSession _session;
    readonly BlockedPluginNode _node;

    public BlockedPluginSettingsViewModel(GraphSession session, NodeModel model, Action<Guid> onUpdated, BlockedPluginNode node) : base(session, model, onUpdated)
    {
        _session = session;
        _node = node;
    }

    public string PluginName => _node.PluginName;

    /// <summary>スキャンで見つけたものではないため、読み込んでいないか (前回落ちたためではなく)。</summary>
    public bool IsUnverified => _node.Reason == PluginBlockReason.Unverified;

    public bool IsCrashed => !IsUnverified;

    /// <summary>プロジェクトに書かれている、プラグインのファイル。</summary>
    public string FilePath => Model.Settings["path"]?.GetValue<string>() ?? "";

    /// <summary>「別のプラグインに差し替え」を頼まれたときの処理 (本体の窓が、起動時に決める。設定欄からは、ノードの ID だけを渡す)。</summary>
    public static Action<Guid>? ReplaceHandler { get; set; }

    [RelayCommand]
    void Replace() => ReplaceHandler?.Invoke(Model.Id);

    /// <summary>解除 (確かめていないものは、許可) して、ノードを作り直す (プラグインを、いま読み込む)。</summary>
    [RelayCommand]
    void Unblock()
    {
        if (IsUnverified) PluginNodes.Trust.Allow(_node.Key);
        else PluginNodes.Blocks.Unblock(_node.Key);
        _session.UpdateNodeSettings(Model.Id, Model.Settings);
        NotifyUpdated(Model.Id);
    }
}
