// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

namespace Tumiki.Audio.Session;

/// <summary>いくつかの操作を 1 つにまとめたもの (複数のサブグラフを一度にほどく、など)。</summary>
public sealed class CompositeCommand(string label, IReadOnlyList<IEditCommand> commands) : IEditCommand
{
    public IReadOnlyCollection<Guid>? EditorCloseTargets
    {
        get
        {
            var targets = new HashSet<Guid>();
            foreach (var command in commands)
            {
                if (command.EditorCloseTargets is not { } ids) return null;
                targets.UnionWith(ids);
            }
            return targets;
        }
    }

    public string Label => label;

    public void Redo(GraphSession session)
    {
        foreach (var c in commands) c.Redo(session);
    }

    public void Undo(GraphSession session)
    {
        for (int i = commands.Count - 1; i >= 0; i--) commands[i].Undo(session);
    }
}
