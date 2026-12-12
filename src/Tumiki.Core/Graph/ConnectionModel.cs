// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

namespace Tumiki.Core.Graph;

/// <summary>出力ポートから入力ポートへの接続。</summary>
public sealed record ConnectionModel(Guid SourceNodeId, string SourcePortId, Guid TargetNodeId, string TargetPortId);

public enum ConnectionCheck
{
    Ok,
    NodeNotFound,
    PortNotFound,
    DirectionMismatch,
    KindMismatch,
    AlreadyConnected,
    WouldCreateCycle,
}
