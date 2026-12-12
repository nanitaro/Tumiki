// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Text.Json.Nodes;
using Tumiki.Audio.Engine;
using Tumiki.Core.Graph;

namespace Tumiki.Plugins;

/// <summary>プラグインを読み込まない理由。</summary>
public enum PluginBlockReason
{
    /// <summary>前回、読み込み中にアプリごと落ちた (<see cref="PluginBlockStore"/>)。</summary>
    Crashed,

    /// <summary>スキャンで見つけたものでも、利用者が許可したものでもない (<see cref="PluginTrust"/>)。</summary>
    Unverified,
}

/// <summary>
/// 読み込まないプラグインの代わりに置くノード (前回、読み込み中にアプリごと落ちたもの、または、確かめていない場所のもの)。
/// 何も出さず、ポートだけを持つ (前回の読み込みで覚えたもの。つなぎ先はそのまま使える)。保存しても、プラグインの状態を含む元の設定が、そのまま残る。
/// 解除 (許可) したあとは、ノードを作り直すと、本物が読み込まれる (<see cref="TryApplySettings"/> が false なので、作り直しになる)。
/// </summary>
public sealed class BlockedPluginNode(IReadOnlyList<PortInfo> ports, string key, string name, PluginBlockReason reason = PluginBlockReason.Crashed) : IAudioNode, IStatefulNode
{
    public IReadOnlyList<PortInfo> Ports { get; } = ports;

    /// <summary><see cref="PluginBlockStore"/> と <see cref="PluginTrust"/> のキー (形式|ファイル|クラス ID)。</summary>
    public string Key { get; } = key;

    public string PluginName { get; } = name;

    public PluginBlockReason Reason { get; } = reason;

    public bool TryApplySettings(JsonObject settings) => false;

    public void CaptureState(JsonObject settings) { } // 本物がないので、元の設定 (前回の状態) を残す

    public void Prepare(EngineFormat format) { }

    public void Process(ProcessContext context) { } // 出力は、エンジンが 0 にしてある

    public void Dispose() { }
}
