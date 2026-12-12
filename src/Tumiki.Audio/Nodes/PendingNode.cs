// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Text.Json.Nodes;
using Tumiki.Audio.Engine;
using Tumiki.Core.Graph;

namespace Tumiki.Audio.Nodes;

/// <summary>
/// 読み込み中のノードの代わりに置く、何も出さないノード。ポートだけを持ち (前回の読み込みで覚えたもの)、つなぎ先はそのまま使える。
/// 読み込みが終わったら、GraphSession が本物のノードに入れ替える。保存したときは、元の設定がそのまま残る。
/// </summary>
public sealed class PendingNode(IReadOnlyList<PortInfo> ports) : IAudioNode, IStatefulNode
{
    public IReadOnlyList<PortInfo> Ports { get; } = ports;

    /// <summary>読み込みに失敗したときの理由。</summary>
    public string? Error { get; internal set; }

    public bool TryApplySettings(JsonObject settings) => true; // 設定は、入れ替えるときに本物のノードへ反映する

    public void CaptureState(JsonObject settings) { } // 本物がまだないので、元の設定を残す

    public void Prepare(EngineFormat format) { }

    public void Process(ProcessContext context) { } // 出力は、エンジンが 0 にしてある

    public void Dispose() { }
}
