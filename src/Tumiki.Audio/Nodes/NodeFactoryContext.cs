// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

namespace Tumiki.Audio.Nodes;

/// <summary>
/// ノードを作るときに参照する、今のエンジンの条件。プラグインのように、作る時点でサンプルレートが必要なノードが使う。
/// 作る直前に、作るのと同じスレッドで設定する (スレッドごとの値なので、別のスレッドで同時に作っても混ざらない)。
/// </summary>
public static class NodeFactoryContext
{
    [ThreadStatic]
    static int s_sampleRate;

    public static int SampleRate
    {
        get => s_sampleRate == 0 ? 48000 : s_sampleRate;
        set => s_sampleRate = value;
    }
}
