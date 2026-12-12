// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

namespace Tumiki.Core.Graph;

/// <summary>ノードと接続の集まり。画面スレッドから編集する。</summary>
public sealed class GraphModel
{
    readonly List<NodeModel> _nodes = [];
    readonly List<ConnectionModel> _connections = [];

    public IReadOnlyList<NodeModel> Nodes => _nodes;

    public IReadOnlyList<ConnectionModel> Connections => _connections;

    public NodeModel? FindNode(Guid id) => _nodes.FirstOrDefault(n => n.Id == id);

    public void AddNode(NodeModel node)
    {
        if (FindNode(node.Id) != null) throw new InvalidOperationException($"同じ ID のノードがあります: {node.Id}");
        _nodes.Add(node);
    }

    /// <summary>ノードと、そのノードにつながる接続を削除する。削除した接続を返す。</summary>
    public IReadOnlyList<ConnectionModel> RemoveNode(Guid id)
    {
        var removed = _connections.Where(c => c.SourceNodeId == id || c.TargetNodeId == id).ToList();
        foreach (var c in removed) _connections.Remove(c);
        _nodes.RemoveAll(n => n.Id == id);
        return removed;
    }

    /// <summary>ノードのポートを設定し直す。なくなったポートや種類が変わったポートの接続を削除して返す。</summary>
    public IReadOnlyList<ConnectionModel> SetPorts(Guid nodeId, IReadOnlyList<PortInfo> ports, bool supportsBypass = true)
    {
        var node = FindNode(nodeId) ?? throw new InvalidOperationException($"ノードがありません: {nodeId}");
        node.Ports = ports;
        node.SupportsBypass = supportsBypass;
        var removed = _connections.Where(c =>
            (c.SourceNodeId == nodeId && !IsValidEnd(node, c.SourcePortId, PortDirection.Output, OtherKind(c, true))) ||
            (c.TargetNodeId == nodeId && !IsValidEnd(node, c.TargetPortId, PortDirection.Input, OtherKind(c, false)))).ToList();
        foreach (var c in removed) _connections.Remove(c);
        return removed;
    }

    PortKind? OtherKind(ConnectionModel c, bool nodeIsSource)
    {
        var other = nodeIsSource ? FindNode(c.TargetNodeId)?.FindPort(c.TargetPortId) : FindNode(c.SourceNodeId)?.FindPort(c.SourcePortId);
        return other?.Kind;
    }

    static bool IsValidEnd(NodeModel node, string portId, PortDirection direction, PortKind? otherKind)
    {
        var port = node.FindPort(portId);
        return port != null && port.Direction == direction && (otherKind == null || port.Kind == otherKind);
    }

    public ConnectionCheck CanConnect(ConnectionModel c)
    {
        var source = FindNode(c.SourceNodeId);
        var target = FindNode(c.TargetNodeId);
        if (source == null || target == null) return ConnectionCheck.NodeNotFound;
        var sourcePort = source.FindPort(c.SourcePortId);
        var targetPort = target.FindPort(c.TargetPortId);
        if (sourcePort == null || targetPort == null) return ConnectionCheck.PortNotFound;
        if (sourcePort.Direction != PortDirection.Output || targetPort.Direction != PortDirection.Input) return ConnectionCheck.DirectionMismatch;
        if (sourcePort.Kind != targetPort.Kind) return ConnectionCheck.KindMismatch;
        if (_connections.Contains(c)) return ConnectionCheck.AlreadyConnected;
        if (GraphTopology.WouldCreateCycle(this, c.SourceNodeId, c.TargetNodeId)) return ConnectionCheck.WouldCreateCycle;
        return ConnectionCheck.Ok;
    }

    public void Connect(ConnectionModel c)
    {
        var check = CanConnect(c);
        if (check != ConnectionCheck.Ok) throw new InvalidOperationException($"接続できません ({check}): {c}");
        _connections.Add(c);
    }

    public bool Disconnect(ConnectionModel c) => _connections.Remove(c);
}
