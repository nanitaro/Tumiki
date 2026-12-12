// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using Tumiki.Core.Graph;
using Tumiki.Audio.Resources;

namespace Tumiki.Audio.Session;

/// <summary>接続の変更 (つなぐ、外す、付け替える)。外した接続とつないだ接続を覚える。</summary>
public sealed class ConnectionsCommand(string label, IReadOnlyList<ConnectionModel> removed, IReadOnlyList<ConnectionModel> added) : IEditCommand
{
    public IReadOnlyCollection<Guid> EditorCloseTargets => [];

    public string Label => label;

    public void Redo(GraphSession session)
    {
        foreach (var c in removed) session.Disconnect(c);
        foreach (var c in added) session.Connect(c);
    }

    public void Undo(GraphSession session)
    {
        foreach (var c in added) session.Disconnect(c);
        foreach (var c in removed) session.Connect(c);
    }
}

/// <summary>ノードの移動 (複数)。</summary>
public sealed class MoveNodesCommand(IReadOnlyList<(Guid Id, double FromX, double FromY, double ToX, double ToY)> moves) : IEditCommand
{
    public IReadOnlyCollection<Guid> EditorCloseTargets => [];

    public string Label => moves.Count == 1 ? Strings.History_MoveNode : string.Format(Strings.History_MoveNodes, moves.Count);

    public void Redo(GraphSession session)
    {
        foreach (var m in moves) session.SetNodePosition(m.Id, m.ToX, m.ToY);
    }

    public void Undo(GraphSession session)
    {
        foreach (var m in moves) session.SetNodePosition(m.Id, m.FromX, m.FromY);
    }
}

/// <summary>ノードの名前の変更。</summary>
public sealed class RenameNodeCommand(Guid id, string from, string to) : IEditCommand
{
    public IReadOnlyCollection<Guid> EditorCloseTargets => [];

    public string Label => Strings.History_Rename;

    public void Redo(GraphSession session) => session.RenameNode(id, to);

    public void Undo(GraphSession session) => session.RenameNode(id, from);
}

/// <summary>ノードのバイパス / ミュートの切り替え (複数)。</summary>
public sealed class NodeModeCommand(string label, IReadOnlyList<(Guid Id, NodeMode From, NodeMode To)> changes) : IEditCommand
{
    public IReadOnlyCollection<Guid> EditorCloseTargets => [];

    public string Label => label;

    public void Redo(GraphSession session)
    {
        foreach (var c in changes) session.SetNodeMode(c.Id, c.To);
    }

    public void Undo(GraphSession session)
    {
        foreach (var c in changes) session.SetNodeMode(c.Id, c.From);
    }
}
