// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Text.Json.Nodes;
using CommunityToolkit.Mvvm.ComponentModel;
using Tumiki.Plugins;

namespace Tumiki.ViewModels;

/// <summary>設定欄の各機能で、初期化中の書き戻しを防ぎ、変更を親の履歴へまとめて渡す。</summary>
public abstract class PluginSettingsSectionViewModel(
    IPluginNode node, Func<JsonObject> current, Action<Action<JsonObject>> commit, Action<string> report) : ObservableObject
{
    protected readonly IPluginNode _node = node;
    bool _loading;

    protected JsonObject Current => current();

    protected string Message { set => report(value); }

    public bool IsLoaded => _node.IsLoaded;

    protected void Load(Action load)
    {
        _loading = true;
        try { load(); }
        finally { _loading = false; }
    }

    protected void Commit(Action<JsonObject> edit)
    {
        if (!_loading) commit(edit);
    }

    public virtual void Refresh() => OnPropertyChanged(nameof(IsLoaded));
}
