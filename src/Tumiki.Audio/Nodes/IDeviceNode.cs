// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using Tumiki.Audio.Devices;

namespace Tumiki.Audio.Nodes;

/// <summary>デバイスを使うノード (入出力ノード)。</summary>
public interface IDeviceNode
{
    /// <summary>必要なデバイスを追加する。</summary>
    void CollectRequirements(DeviceRequirements requirements);

    /// <summary>開いたデバイスを受け取る。null ならエンジンが止まった。オーディオスレッドからの参照と競合しないよう、参照の差し替えだけをする。</summary>
    void AttachDevices(DeviceSet? devices);
}
