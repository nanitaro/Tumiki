// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using Tumiki.Audio.Engine;
using Tumiki.Audio.Nodes;

namespace Tumiki.Audio.Session;

/// <summary>
/// MIDI ファイル再生ノードのテンポを、画面のテンポ (トランスポート) へ反映する (オーディオスレッド)。
/// ノードの <c>Process</c> ではなく、トランスポートを決める前に書くのは、<c>Process</c> で書くと、そのブロックが古いテンポで進むため。
/// 外部の MIDI クロックが届いているあいだは、何も書かない (外部を優先する。クロックが止まると、ファイルのテンポに戻る)。
/// </summary>
internal sealed class MidiFileTempoTap(Func<MidiFilePlayerNode?> source, Func<bool> externalClockActive) : IEngineTap
{
    public void BeforeTransport(int frames, Transport transport)
    {
        if (source() is not { } player || externalClockActive()) return;
        if (player.TempoFor(transport) is not { } tempo) return;
        // 変わっていないときは書かない (画面側の変更通知を、むやみに出さないため)
        if (Math.Abs(tempo - transport.Tempo) > 0.01) transport.Tempo = tempo;
    }

    public void AfterBlock(int frames, in TransportState state) { }
}
