// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

namespace Tumiki.Core.Graph;

public static class GraphTopology
{
    /// <summary>
    /// 接続の向きに沿った処理順 (トポロジカルソート) を返す。入力のないノードは追加順を保つ。
    /// ループがあれば例外を投げる (接続時に拒否しているので、通常は起きない)。
    /// </summary>
    public static IReadOnlyList<NodeModel> Sort(GraphModel graph)
    {
        var indegree = graph.Nodes.ToDictionary(n => n.Id, _ => 0);
        var edges = graph.Nodes.ToDictionary(n => n.Id, _ => new List<Guid>());
        foreach (var c in graph.Connections.DistinctBy(c => (c.SourceNodeId, c.TargetNodeId)))
        {
            if (!edges.ContainsKey(c.SourceNodeId) || !indegree.ContainsKey(c.TargetNodeId)) continue;
            edges[c.SourceNodeId].Add(c.TargetNodeId);
            indegree[c.TargetNodeId]++;
        }

        var order = new List<NodeModel>(graph.Nodes.Count);
        var ready = new Queue<NodeModel>(graph.Nodes.Where(n => indegree[n.Id] == 0));
        while (ready.Count > 0)
        {
            var node = ready.Dequeue();
            order.Add(node);
            foreach (var next in edges[node.Id])
            {
                if (--indegree[next] == 0) ready.Enqueue(graph.FindNode(next)!);
            }
        }

        if (order.Count != graph.Nodes.Count) throw new InvalidOperationException("グラフにループがあります");
        return order;
    }

    /// <summary>source → target をつなぐと、ループになるか。</summary>
    public static bool WouldCreateCycle(GraphModel graph, Guid source, Guid target)
    {
        if (source == target) return true;
        // target から下流へたどって source に着けばループになる
        var visited = new HashSet<Guid>();
        var stack = new Stack<Guid>();
        stack.Push(target);
        while (stack.Count > 0)
        {
            var id = stack.Pop();
            if (id == source) return true;
            if (!visited.Add(id)) continue;
            foreach (var c in graph.Connections)
            {
                if (c.SourceNodeId == id) stack.Push(c.TargetNodeId);
            }
        }
        return false;
    }
}
