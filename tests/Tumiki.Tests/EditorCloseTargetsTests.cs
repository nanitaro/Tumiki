// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using Tumiki.Audio.Nodes;
using Tumiki.Audio.Session;
using Tumiki.Core.Graph;
using Tumiki.Core.Project;

namespace Tumiki.Tests;

public sealed class EditorCloseTargetsTests
{
    [Fact]
    public void 状態だけの編集では_エディタを閉じない()
    {
        var id = Guid.NewGuid();
        IEditCommand[] commands =
        [
            new MoveNodesCommand([(id, 0, 0, 1, 1)]),
            new ConnectionsCommand("接続", [], []),
            new RenameNodeCommand(id, "前", "後"),
            new NodeModeCommand("ミュート", [(id, NodeMode.Normal, NodeMode.Mute)]),
            new NodeSettingsCommand(id, [], []),
        ];
        foreach (var command in commands) Assert.Empty(Assert.IsAssignableFrom<IReadOnlyCollection<Guid>>(command.EditorCloseTargets));
    }

    [Fact]
    public void ノードの追加と削除と差し替えと貼り付けでは_対象だけを閉じる()
    {
        using var session = new GraphSession();
        var affected = session.AddNode(GainNode.TypeId, 0, 0);
        var unrelated = session.AddNode(GainNode.TypeId, 1, 1);
        var document = session.CaptureNode(affected.Id);
        IEditCommand[] commands =
        [
            new AddNodeCommand(affected.Id),
            new RemoveNodesCommand([affected.Id]),
            new ReplaceNodeCommand(affected.Id, document),
            new PasteNodesCommand([document], []),
        ];
        foreach (var command in commands)
        {
            Assert.Equal(affected.Id, Assert.Single(command.EditorCloseTargets!));
            Assert.DoesNotContain(unrelated.Id, command.EditorCloseTargets!);
        }
    }

    [Fact]
    public void まとめる操作とほどく操作は_両方向で作り直すノードを知らせる()
    {
        using var session = new GraphSession();
        var first = session.AddNode(GainNode.TypeId, 0, 0);
        var second = session.AddNode(GainNode.TypeId, 1, 1);
        var group = new GroupCommand([first.Id, second.Id]);
        group.Redo(session);
        var groupId = group.GroupId!.Value;
        Assert.True(new HashSet<Guid>([first.Id, second.Id, groupId]).SetEquals(group.EditorCloseTargets));

        var ungroup = new UngroupCommand(groupId);
        Assert.Equal(groupId, Assert.Single(ungroup.EditorCloseTargets));
        ungroup.Redo(session);
        Assert.True(new HashSet<Guid>([groupId, .. ungroup.Restored]).SetEquals(ungroup.EditorCloseTargets));
        ungroup.Undo(session);
        Assert.Contains(groupId, ungroup.EditorCloseTargets);
        Assert.Equal(3, ungroup.EditorCloseTargets.Count);
    }

    [Fact]
    public void 複合操作は_対象を重複なくまとめ_対象不明の操作があれば全体を閉じる()
    {
        var id = Guid.NewGuid();
        IEditCommand composite = new CompositeCommand("まとめて", [new AddNodeCommand(id), new RemoveNodesCommand([id])]);
        Assert.Equal(id, Assert.Single(composite.EditorCloseTargets!));
        composite = new CompositeCommand("対象不明", [new AddNodeCommand(id), new UnknownCommand()]);
        Assert.Null(composite.EditorCloseTargets);
    }

    sealed class UnknownCommand : IEditCommand
    {
        public string Label => "対象不明";
        public void Undo(GraphSession session) { }
        public void Redo(GraphSession session) { }
    }
}
