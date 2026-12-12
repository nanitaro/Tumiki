// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using Tumiki.Core.Graph;

namespace Tumiki.Audio.Session;

/// <summary>読み込み中だったノードが、本物に入れ替わった。Removed は、ポートが変わったために外れた接続。</summary>
public sealed class NodeLoadedEventArgs(Guid id, IReadOnlyList<ConnectionModel> removed) : EventArgs
{
    public Guid Id { get; } = id;

    public IReadOnlyList<ConnectionModel> Removed { get; } = removed;
}
