// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Tumiki.Audio.Nodes;
using Tumiki.Core.Graph;
using Tumiki.Core.Project;
using Tumiki.Audio.Resources;

namespace Tumiki.Audio.Session;

/// <summary>コピーしたノードと、それらの間の接続。クリップボードには JSON で入れる (別の Tumiki へも貼り付けられる)。</summary>
public sealed class NodeClip
{
    /// <summary>クリップボードのデータの形式の名前。</summary>
    public const string ClipboardFormat = "Tumiki.Nodes.v1";

    static readonly JsonSerializerOptions s_options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() },
    };

    public List<NodeDocument> Nodes { get; set; } = [];

    /// <summary>コピーしたノードどうしの接続だけ (外とつながっていた接続は写さない)。</summary>
    public List<ConnectionModel> Connections { get; set; } = [];

    public string ToJson() => JsonSerializer.Serialize(this, s_options);

    public static NodeClip? FromJson(string json)
    {
        try { return JsonSerializer.Deserialize<NodeClip>(json, s_options); }
        catch (JsonException) { return null; }
    }

    /// <summary>選んだノードを、中の状態 (プラグインの状態など) も含めて写す。</summary>
    public static NodeClip Capture(GraphSession session, IReadOnlyCollection<Guid> ids)
    {
        var set = ids.ToHashSet();
        return new NodeClip
        {
            Nodes = [.. session.Graph.Nodes.Where(n => set.Contains(n.Id)).Select(n => session.CaptureNode(n.Id))],
            Connections = [.. session.Graph.Connections.Where(c => set.Contains(c.SourceNodeId) && set.Contains(c.TargetNodeId))],
        };
    }

    /// <summary>
    /// 新しい ID を振った写しを作る (同じ ID のノードは、グラフに 2 つ置けないため)。位置は (dx, dy) ずらす。
    /// サブグラフは、中のノードの ID も振り直す (ほどいたときに、元のサブグラフの中のノードとぶつからないように)。
    /// </summary>
    public (List<NodeDocument> Nodes, List<ConnectionModel> Connections) WithNewIds(double dx, double dy)
    {
        var map = Nodes.ToDictionary(n => n.Id, _ => Guid.NewGuid());
        var nodes = Nodes.Select(n => Renew(n, map[n.Id], dx, dy)).ToList();
        var connections = Connections
            .Where(c => map.ContainsKey(c.SourceNodeId) && map.ContainsKey(c.TargetNodeId))
            .Select(c => c with { SourceNodeId = map[c.SourceNodeId], TargetNodeId = map[c.TargetNodeId] })
            .ToList();
        return (nodes, connections);
    }

    static NodeDocument Renew(NodeDocument source, Guid id, double dx, double dy)
    {
        var copy = NodeDocument.From(source.ToModel());
        copy.Id = id;
        copy.X += dx;
        copy.Y += dy;
        if (copy.TypeId == SubgraphNode.TypeId) RenewInner(copy.Settings);
        return copy;
    }

    /// <summary>サブグラフの設定の中のノードと接続に、新しい ID を振る (入れ子のサブグラフも)。入口と出口の ID はそのまま。</summary>
    static void RenewInner(JsonObject settings)
    {
        var definition = SubgraphDefinition.Read(settings);
        var map = definition.Nodes.ToDictionary(n => n.Id, _ => Guid.NewGuid());
        Guid Map(Guid id) => map.TryGetValue(id, out var renewed) ? renewed : id;
        definition.Nodes = [.. definition.Nodes.Select(n => Renew(n, map[n.Id], 0, 0))];
        definition.Connections = [.. definition.Connections.Select(c => c with { SourceNodeId = Map(c.SourceNodeId), TargetNodeId = Map(c.TargetNodeId) })];
        definition.Write(settings);
    }
}

/// <summary>ノードの貼り付け (複製も)。元に戻すときは、状態を書き出してから消す (やり直しで同じ状態に戻すため)。</summary>
public sealed class PasteNodesCommand(IReadOnlyList<NodeDocument> nodes, IReadOnlyList<ConnectionModel> connections, string? label = null) : IEditCommand
{
    List<NodeDocument> _nodes = [.. nodes];

    public IReadOnlyCollection<Guid> EditorCloseTargets => NodeIds;

    public string Label => label ?? Strings.History_Paste;

    public IReadOnlyList<Guid> NodeIds => [.. _nodes.Select(n => n.Id)];

    public void Redo(GraphSession session)
    {
        foreach (var node in _nodes) session.AddNode(node);
        foreach (var c in connections) session.Connect(c);
    }

    public void Undo(GraphSession session)
    {
        _nodes = [.. _nodes.Where(n => session.Graph.FindNode(n.Id) != null).Select(n => session.CaptureNode(n.Id))];
        foreach (var node in _nodes) session.RemoveNode(node.Id);
    }
}
