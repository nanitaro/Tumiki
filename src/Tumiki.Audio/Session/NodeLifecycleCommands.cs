// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using Tumiki.Core.Graph;
using Tumiki.Core.Project;
using Tumiki.Audio.Resources;

namespace Tumiki.Audio.Session;

/// <summary>ノードの追加。元に戻すときに、ノードの状態を書き出してから消す (やり直しで同じ状態に戻すため)。</summary>
public sealed class AddNodeCommand(Guid id, string? label = null) : IEditCommand
{
    NodeDocument? _document;

    public IReadOnlyCollection<Guid> EditorCloseTargets => [id];

    public string Label => label ?? Strings.History_AddNode;

    public void Undo(GraphSession session)
    {
        _document = session.CaptureNode(id);
        session.RemoveNode(id);
    }

    public void Redo(GraphSession session)
    {
        if (_document != null) session.AddNode(_document);
    }
}

/// <summary>ノードの削除 (複数)。消す前に、ノードの状態とつながっていた接続を書き出しておく。</summary>
public sealed class RemoveNodesCommand(IReadOnlyList<Guid> ids) : IEditCommand
{
    List<NodeDocument> _documents = [];
    List<ConnectionModel> _connections = [];

    public IReadOnlyCollection<Guid> EditorCloseTargets => ids;

    public string Label => ids.Count == 1 ? Strings.History_DeleteNode : string.Format(Strings.History_DeleteNodes, ids.Count);

    public void Redo(GraphSession session)
    {
        var present = ids.Where(id => session.Graph.FindNode(id) != null).ToList();
        _documents = [.. present.Select(session.CaptureNode)];
        _connections = [];
        foreach (var id in present) _connections.AddRange(session.RemoveNode(id));
    }

    public void Undo(GraphSession session)
    {
        foreach (var document in _documents) session.AddNode(document);
        foreach (var c in _connections.Distinct()) session.Connect(c);
    }
}

/// <summary>
/// ノードを、別の種類・設定のノードに差し替える (読み込めなかったプラグインを、別のプラグインにする、など)。
/// ID・位置・モードは、新しいノードの書き出し (<paramref name="replacement"/>。ID は同じ) のとおり。
/// つなぎ直しは、<see cref="PortMapper"/> で、古いポートと新しいポートを対応づけて行う。対応が付かないポートの接続は、外れる。
/// </summary>
public sealed class ReplaceNodeCommand(Guid id, NodeDocument replacement, string? label = null) : IEditCommand
{
    NodeDocument? _previous;
    List<ConnectionModel> _removed = [];

    public IReadOnlyCollection<Guid> EditorCloseTargets => [id];

    public string Label => label ?? Strings.History_ReplaceNode;

    /// <summary>差し替えで外れた接続の数 (やり直したあと、画面が知らせる)。</summary>
    public int DroppedConnections { get; private set; }

    public void Redo(GraphSession session)
    {
        var model = session.Graph.FindNode(id) ?? throw new InvalidOperationException($"ノードがありません: {id}");
        var oldPorts = model.Ports;
        _previous = session.CaptureNode(id);
        _removed = [.. session.RemoveNode(id).Distinct()];
        var added = session.AddNode(replacement);
        var map = PortMapper.Map(oldPorts, added.Ports);

        DroppedConnections = 0;
        foreach (var c in _removed)
        {
            var source = c.SourceNodeId == id ? map.GetValueOrDefault(c.SourcePortId) : c.SourcePortId;
            var target = c.TargetNodeId == id ? map.GetValueOrDefault(c.TargetPortId) : c.TargetPortId;
            if (source == null || target == null || session.Connect(c with { SourcePortId = source, TargetPortId = target }) != ConnectionCheck.Ok)
                DroppedConnections++;
        }
    }

    public void Undo(GraphSession session)
    {
        if (_previous == null) return;
        session.RemoveNode(id);
        session.AddNode(_previous);
        foreach (var c in _removed) session.Connect(c);
    }
}
