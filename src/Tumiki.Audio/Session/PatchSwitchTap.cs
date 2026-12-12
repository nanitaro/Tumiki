// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using Tumiki.Audio.Engine;

namespace Tumiki.Audio.Session;

/// <summary>
/// パッチを切り替える MIDI のプログラムチェンジを見張る。オーディオスレッドでは番号を覚えるだけにし、
/// 切り替え (プラグインの読み込み) は画面スレッドが TakeRequest で受け取って行う。
/// </summary>
internal sealed class PatchSwitchTap(MidiBuffer source, int channel) : IEngineTap
{
    int _pending = -1;

    public void BeforeTransport(int frames, Transport transport) { }

    public void AfterBlock(int frames, in TransportState state)
    {
        foreach (ref readonly var m in source.Messages)
        {
            if (m.Command == 0xC0 && (channel == 0 || m.Channel == channel - 1)) Volatile.Write(ref _pending, m.Data1);
        }
    }

    /// <summary>届いたプログラムチェンジの番号を取り出す。なければ -1 (画面スレッド)。</summary>
    public int TakeRequest() => Interlocked.Exchange(ref _pending, -1);
}
