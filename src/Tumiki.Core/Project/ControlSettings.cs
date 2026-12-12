// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using Tumiki.Core.Devices;

namespace Tumiki.Core.Project;

/// <summary>外部から操作できること。</summary>
public enum ControlKind
{
    /// <summary>ノードのミュート (入れる / 切る / 切り替え)。</summary>
    Mute,

    /// <summary>ノードのバイパス。</summary>
    Bypass,

    /// <summary>ゲインノードのゲイン (dB)。</summary>
    Gain,

    TransportPlay,

    TransportStop,

    TransportToggle,

    /// <summary>テンポ (BPM)。</summary>
    Tempo,

    Panic,

    /// <summary>パッチの切り替え (0 から数える)。</summary>
    Patch,

    /// <summary>次のパッチへ (端の動きは、<see cref="PatchSwitchSettings.WrapAround"/>)。</summary>
    PatchNext,

    /// <summary>前のパッチへ。</summary>
    PatchPrevious,
}

/// <summary>割り当てる MIDI の種類。</summary>
public enum ControlSource
{
    Cc,
    Note,
}

/// <summary>
/// 外部操作 (MIDI の割り当てと OSC)。OSC のアドレスは決め打ち (割り当ては要らない): /transport/play /transport/stop /transport/toggle、
/// /tempo、/panic、/patch、/node/&lt;ノード名&gt;/mute|bypass|gain。
/// </summary>
public sealed class ControlSettings
{
    /// <summary>OSC (UDP) を受け取るか。</summary>
    public bool OscEnabled { get; set; }

    /// <summary>OSC を受け取る UDP のポート。</summary>
    public int OscPort { get; set; } = 9000;

    /// <summary>
    /// このパソコンの外 (ネットワークの、ほかの機器: タブレットなど) からの OSC も受け取るか。false (既定) なら、このパソコンの中のアプリからだけ
    /// (ネットワークには開かないので、Windows のファイアウォールの確認も出ない)。
    /// </summary>
    public bool OscAllowRemote { get; set; }

    public List<ControlBinding> Bindings { get; set; } = [];
}

/// <summary>MIDI の CC / ノートを、操作に割り当てる 1 行。</summary>
public sealed class ControlBinding
{
    public MidiDeviceRef? Device { get; set; }

    /// <summary>1〜16。0 はすべてのチャンネル。</summary>
    public int Channel { get; set; }

    public ControlSource Source { get; set; } = ControlSource.Cc;

    /// <summary>CC 番号、またはノート番号 (0〜127)。</summary>
    public int Number { get; set; }

    public ControlKind Kind { get; set; } = ControlKind.Mute;

    /// <summary>ミュート・バイパス・ゲインの対象のノード。</summary>
    public Guid? NodeId { get; set; }

    /// <summary>ゲイン (dB) とテンポ (BPM) の、値 0 のときの値。</summary>
    public double Min { get; set; }

    /// <summary>ゲイン (dB) とテンポ (BPM) の、値 127 のときの値。</summary>
    public double Max { get; set; } = 1;

    /// <summary>ミュート・バイパス: true なら押すたびに切り替え、false なら押している (値が 64 以上の) あいだだけ入れる。</summary>
    public bool Toggle { get; set; } = true;

    /// <summary>パッチの切り替えで、何番目か (0 から)。</summary>
    public int PatchIndex { get; set; }
}
