// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

namespace Tumiki.Audio.Nodes;

/// <summary>
/// 録音ノードの「いつ録るか」。画面は、「録音する」と「再生中だけ録る」の排他の 2 つのチェックで選ぶ (どちらも外せば録音しない)。
/// 保存するのは、今までどおり <c>armed</c> と <c>followTransport</c> の 2 つ (古いファイルを読めるように)。
/// </summary>
public enum RecordTrigger
{
    /// <summary>録音しない。</summary>
    Off,

    /// <summary>エンジンが動いているあいだ、トランスポートに関係なく録る。</summary>
    Always,

    /// <summary>トランスポートが再生中のあいだだけ録る。</summary>
    WhilePlaying,
}

public static class RecordTriggers
{
    public static RecordTrigger From(bool armed, bool followTransport) =>
        !armed ? RecordTrigger.Off : followTransport ? RecordTrigger.WhilePlaying : RecordTrigger.Always;

    public static bool IsArmed(this RecordTrigger trigger) => trigger != RecordTrigger.Off;

    /// <summary>
    /// 設定の <c>followTransport</c> に書く値。録音しないときは、前の値を残す (null を返す。次に選ぶまで、保存しておくだけ)。
    /// </summary>
    public static bool? FollowTransport(this RecordTrigger trigger) => trigger switch
    {
        RecordTrigger.Always => false,
        RecordTrigger.WhilePlaying => true,
        _ => null,
    };
}
