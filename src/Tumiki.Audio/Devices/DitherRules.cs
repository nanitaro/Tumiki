// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using Tumiki.Core.Devices;

namespace Tumiki.Audio.Devices;

/// <summary>画面でディザの選択欄を有効にするかを決める。判定は PcmOutputConverter (有効 32bit 未満の PCM だけにかける) と同じ考え方。</summary>
public static class DitherRules
{
    /// <summary>
    /// このビット深度で出力するときにディザが効くか。float と 32bit PCM では効かない。
    /// 自動は、デバイスによって 16bit に落ちることがあるので、効くものとして扱う。
    /// </summary>
    public static bool AppliesTo(AudioBitDepth bitDepth) => bitDepth is AudioBitDepth.Auto or AudioBitDepth.Pcm16 or AudioBitDepth.Pcm24;
}
