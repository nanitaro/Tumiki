// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using Tumiki.Core.Project;
using Tumiki.Audio.Resources;

namespace Tumiki.Audio.Session;

/// <summary>ノードをサブグラフにまとめる。やり直すときは、前と同じ ID のサブグラフを作る (後の操作が、その ID を指しているため)。</summary>
public sealed class GroupCommand(IReadOnlyList<Guid> ids, string? name = null) : IEditCommand
{
    Guid? _groupId;

    public IReadOnlyCollection<Guid> EditorCloseTargets => _groupId is { } id ? [.. ids, id] : ids;

    public string Label => Strings.History_Group;

    public Guid? GroupId => _groupId;

    public void Redo(GraphSession session) => _groupId = session.Group(ids, name, _groupId).Id;

    public void Undo(GraphSession session)
    {
        if (_groupId is { } id) session.Ungroup(id);
    }
}

/// <summary>サブグラフをほどく。元に戻すときは、同じ ID・名前・位置のサブグラフにまとめ直す。</summary>
public sealed class UngroupCommand(Guid groupId) : IEditCommand
{
    IReadOnlyList<Guid> _restored = [];
    string _name = Strings.Session_SubgraphName;
    double _x, _y;

    public IReadOnlyCollection<Guid> EditorCloseTargets => [groupId, .. _restored];

    public string Label => Strings.History_Ungroup;

    public IReadOnlyList<Guid> Restored => _restored;

    public void Redo(GraphSession session)
    {
        if (session.Graph.FindNode(groupId) is { } group) (_name, _x, _y) = (group.Name, group.X, group.Y);
        _restored = session.Ungroup(groupId);
    }

    public void Undo(GraphSession session)
    {
        session.Group(_restored, _name, groupId);
        session.SetNodePosition(groupId, _x, _y);
    }
}
