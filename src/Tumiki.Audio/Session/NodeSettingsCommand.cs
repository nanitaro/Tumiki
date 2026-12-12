// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Text.Json.Nodes;
using Tumiki.Core.Graph;
using Tumiki.Audio.Resources;

namespace Tumiki.Audio.Session;

/// <summary>
/// ノードの設定の変更。同じノードへの変更が続けて (1 秒以内に) 来たら、1 つにまとめる。
/// ポートが変わって外れた接続は、元に戻すときにつなぎ直す。
/// </summary>
public sealed class NodeSettingsCommand : IEditCommand
{
    /// <summary>続けての変更をまとめる間隔。</summary>
    public static TimeSpan MergeWindow { get; set; } = TimeSpan.FromSeconds(1);

    readonly Guid _id;
    readonly JsonObject _before;
    JsonObject _after;
    long _timestamp;
    readonly List<ConnectionModel> _removed = [];

    public NodeSettingsCommand(Guid id, JsonObject before, JsonObject after, Func<long>? clock = null)
    {
        _id = id;
        _before = (JsonObject)before.DeepClone();
        _after = (JsonObject)after.DeepClone();
        _clock = clock ?? (() => Environment.TickCount64);
        _timestamp = _clock();
    }

    readonly Func<long> _clock;

    public IReadOnlyCollection<Guid> EditorCloseTargets => [];

    public string Label => Strings.History_ChangeSettings;

    public void Redo(GraphSession session)
    {
        foreach (var c in session.UpdateNodeSettings(_id, _after))
            if (!_removed.Contains(c)) _removed.Add(c);
    }

    public void Undo(GraphSession session)
    {
        session.UpdateNodeSettings(_id, _before);
        foreach (var c in _removed) session.Connect(c);
    }

    public bool TryMerge(IEditCommand next)
    {
        if (next is not NodeSettingsCommand other || other._id != _id) return false;
        if (other._timestamp - _timestamp > MergeWindow.TotalMilliseconds) return false;
        _after = other._after;
        _timestamp = other._timestamp;
        foreach (var c in other._removed)
            if (!_removed.Contains(c)) _removed.Add(c);
        return true;
    }
}
