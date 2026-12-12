// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Text.Json.Nodes;
using Tumiki.Audio.Nodes;
using Tumiki.Core.Graph;
using Tumiki.Core.Project;
using Tumiki.Audio.Resources;

namespace Tumiki.Audio.Session;

public sealed partial class GraphSession
{
    // ---- サブグラフ ----

    /// <summary>
    /// 選んだノードを 1 つのサブグラフのノードにまとめる。選んだノードの外とつながっていた接続は、サブグラフのノードのポートにつなぎ替える。
    /// 音や MIDI のデバイスにつながるノード (入出力のノード) と、読み込み中のノードは、まとめられない。
    /// </summary>
    /// <param name="groupId">サブグラフのノードの ID。省略すると新しく作る (やり直しの操作で、前と同じ ID にするときに渡す)。</param>
    /// <param name="name">サブグラフの名前。省略すると、今の表示言語の「サブグラフ」(保存されるので、作ったときの言語で残る)。</param>
    public NodeModel Group(IReadOnlyCollection<Guid> ids, string? name = null, Guid? groupId = null)
    {
        name ??= Strings.Session_SubgraphName;
        var set = ids.ToHashSet();
        if (set.Count == 0) throw new InvalidOperationException(Strings.Session_NoNodesToGroup);
        foreach (var id in set)
        {
            var model = Graph.FindNode(id) ?? throw new ArgumentException($"ノードがありません: {id}");
            if (_nodes[id] is IDeviceNode) throw new InvalidOperationException(string.Format(Strings.Session_CannotGroupDevice, model.Name));
            if (_nodes[id] is PendingNode) throw new InvalidOperationException(string.Format(Strings.Session_CannotGroupLoading, model.Name));
        }

        CaptureStates();
        var inner = Graph.Connections.Where(c => set.Contains(c.SourceNodeId) && set.Contains(c.TargetNodeId)).ToList();
        var incoming = Graph.Connections.Where(c => !set.Contains(c.SourceNodeId) && set.Contains(c.TargetNodeId)).ToList();
        var outgoing = Graph.Connections.Where(c => set.Contains(c.SourceNodeId) && !set.Contains(c.TargetNodeId)).ToList();

        // 外から入るポート (中の入力ポートごとに 1 つ) と、外へ出るポート (中の出力ポートごとに 1 つ) を決める
        var definition = new SubgraphDefinition();
        var inputIds = new Dictionary<(Guid, string), string>();
        foreach (var c in incoming)
        {
            if (inputIds.ContainsKey((c.TargetNodeId, c.TargetPortId))) continue;
            var target = Graph.FindNode(c.TargetNodeId)!;
            var id = $"in{inputIds.Count + 1}";
            inputIds[(c.TargetNodeId, c.TargetPortId)] = id;
            definition.Inputs.Add(new SubgraphPort(id, $"{target.Name}: {target.FindPort(c.TargetPortId)!.Name}", target.FindPort(c.TargetPortId)!.Kind));
        }
        var outputIds = new Dictionary<(Guid, string), string>();
        foreach (var c in outgoing)
        {
            if (outputIds.ContainsKey((c.SourceNodeId, c.SourcePortId))) continue;
            var source = Graph.FindNode(c.SourceNodeId)!;
            var id = $"out{outputIds.Count + 1}";
            outputIds[(c.SourceNodeId, c.SourcePortId)] = id;
            definition.Outputs.Add(new SubgraphPort(id, $"{source.Name}: {source.FindPort(c.SourcePortId)!.Name}", source.FindPort(c.SourcePortId)!.Kind));
        }

        var members = Graph.Nodes.Where(n => set.Contains(n.Id)).ToList();
        definition.Nodes = [.. members.Select(NodeDocument.From)];
        definition.Connections =
        [
            .. inner,
            .. inputIds.Select(p => new ConnectionModel(SubgraphIds.Input, p.Value, p.Key.Item1, p.Key.Item2)),
            .. outputIds.Select(p => new ConnectionModel(p.Key.Item1, p.Key.Item2, SubgraphIds.Output, p.Value)),
        ];
        var settings = new JsonObject();
        definition.Write(settings);

        // 選んだノードを外し (外した接続はまとめて作り直す)、サブグラフのノードを置く
        var x = members.Average(n => n.X);
        var y = members.Average(n => n.Y);
        foreach (var id in set)
        {
            Graph.RemoveNode(id);
            if (_nodes.Remove(id, out var node)) Engine.Retire(node);
        }
        var group = groupId is { } fixedId
            ? AddNode(new NodeDocument { Id = fixedId,TypeId = SubgraphNode.TypeId, Name = name, X = x, Y = y, Settings = settings })
            : AddNode(SubgraphNode.TypeId, x, y, settings, name);
        foreach (var c in incoming.Select(c => new ConnectionModel(c.SourceNodeId, c.SourcePortId, group.Id, inputIds[(c.TargetNodeId, c.TargetPortId)])).Distinct())
            if (Graph.CanConnect(c) == ConnectionCheck.Ok) Graph.Connect(c);
        foreach (var c in outgoing.Select(c => new ConnectionModel(group.Id, outputIds[(c.SourceNodeId, c.SourcePortId)], c.TargetNodeId, c.TargetPortId)).Distinct())
            if (Graph.CanConnect(c) == ConnectionCheck.Ok) Graph.Connect(c);
        OnGraphChanged(devicesMayChange: false);
        return group;
    }

    /// <summary>サブグラフを、元のノードと接続に戻す。サブグラフのポートにつながっていた外の接続は、中のノードにつなぎ直す。戻したノードの ID を返す。</summary>
    public IReadOnlyList<Guid> Ungroup(Guid id)
    {
        if (_nodes.GetValueOrDefault(id) is not SubgraphNode)
            throw new InvalidOperationException("サブグラフではありません");
        CaptureStates();
        var group = Graph.FindNode(id)!;
        var definition = SubgraphDefinition.Read(group.Settings);
        var outerIn = Graph.Connections.Where(c => c.TargetNodeId == id).ToList();
        var outerOut = Graph.Connections.Where(c => c.SourceNodeId == id).ToList();

        Graph.RemoveNode(id);
        if (_nodes.Remove(id, out var old)) Engine.Retire(old);

        var restored = new List<Guid>();
        foreach (var doc in definition.Nodes)
        {
            var type = NodeRegistry.Find(doc.TypeId);
            if (type == null) continue;
            AddNodeTo(Graph, _nodes, doc.ToModel(), type);
            restored.Add(doc.Id);
        }

        var connections = new List<ConnectionModel>();
        foreach (var c in definition.Connections)
        {
            if (c.SourceNodeId == SubgraphIds.Input)
            {
                // サブグラフの入力ポートにつながっていた外の接続を、中の接続先へつなぎ直す
                foreach (var outer in outerIn.Where(o => o.TargetPortId == c.SourcePortId))
                    connections.Add(new ConnectionModel(outer.SourceNodeId, outer.SourcePortId, c.TargetNodeId, c.TargetPortId));
            }
            else if (c.TargetNodeId == SubgraphIds.Output)
            {
                foreach (var outer in outerOut.Where(o => o.SourcePortId == c.TargetPortId))
                    connections.Add(new ConnectionModel(c.SourceNodeId, c.SourcePortId, outer.TargetNodeId, outer.TargetPortId));
            }
            else
            {
                connections.Add(c);
            }
        }
        foreach (var c in connections.Distinct())
            if (Graph.CanConnect(c) == ConnectionCheck.Ok) Graph.Connect(c);
        OnGraphChanged(devicesMayChange: false);
        return restored;
    }
}
