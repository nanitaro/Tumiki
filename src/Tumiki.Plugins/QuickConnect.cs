// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using Tumiki.Audio.Nodes;
using Tumiki.Core.Graph;
using Tumiki.Core.Plugins;

namespace Tumiki.Plugins;

/// <summary>
/// ポートから空いた所へドラッグしたときの、「つなげるノードを検索して足す」の判定 (画面に依存しないので、テストできる)。
/// 出力ポートからなら、同じ種類 (音 / MIDI) の入力ポートを持つノード、入力ポートからなら、同じ種類の出力ポートを持つノードが、候補になる。
/// </summary>
public static class QuickConnect
{
    /// <summary>ports の中で、source につなげる最初のポート (種類が同じで、向きが反対)。なければ null。</summary>
    public static PortInfo? FindTarget(IReadOnlyList<PortInfo> ports, PortInfo source) =>
        ports.FirstOrDefault(p => p.Kind == source.Kind && p.Direction != source.Direction);

    /// <summary>
    /// 候補のうち、source につなげるポートを持つものだけを残す (順番はそのまま)。
    /// プラグインは、まだ読み込んでいないので、足したときの標準のポート (<paramref name="pluginPorts"/>) で見分ける。
    /// </summary>
    public static IReadOnlyList<QuickAddItem> Filter(IEnumerable<QuickAddItem> items, PortInfo source,
        Func<NodeTypeInfo, IReadOnlyList<PortInfo>> nodePorts, Func<PluginInfo, IReadOnlyList<PortInfo>> pluginPorts) =>
    [
        .. items.Where(item =>
        {
            var ports = item.Node != null ? nodePorts(item.Node) : item.Plugin != null ? pluginPorts(item.Plugin) : [];
            return FindTarget(ports, source) != null;
        }),
    ];

    /// <summary>
    /// ドラッグの元のポートと、新しいノードのポートから、接続を作る。ドラッグの元が入力ポートなら、新しいノードの出力から、
    /// 出力ポートなら、新しいノードの入力へ (接続は、いつも、出力から入力)。
    /// </summary>
    public static ConnectionModel Connection(Guid sourceNodeId, PortInfo source, Guid newNodeId, PortInfo target) =>
        source.Direction == PortDirection.Input
            ? new ConnectionModel(newNodeId, target.Id, sourceNodeId, source.Id)
            : new ConnectionModel(sourceNodeId, source.Id, newNodeId, target.Id);
}
