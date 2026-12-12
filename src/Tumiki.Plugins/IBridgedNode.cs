// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

namespace Tumiki.Plugins;

/// <summary>プラグインを別プロセス (ブリッジ) で動かしているノード。画面が、状態を表示して、再起動できるようにする。</summary>
public interface IBridgedNode
{
    /// <summary>どのブリッジで動かしているかの説明 (例: "x86 の別プロセス")。</summary>
    string BridgeDescription { get; }

    /// <summary>設定によらず、別プロセスでしか動かせないか (64bit の本体での 32bit のプラグインなど、ビット数が本体と違う)。</summary>
    bool RequiresBridge { get; }

    /// <summary>ブリッジのプロセスが動いていて、応答するか。</summary>
    bool IsBridgeAlive { get; }

    /// <summary>ブリッジが時間内に答えず、そのブロックを無音にした回数。</summary>
    int MissedBlocks { get; }

    /// <summary>ブリッジを起動し直して、最後に取り出せた状態を読み込む。</summary>
    void Restart();
}
