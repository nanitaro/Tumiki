// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

namespace Tumiki.Plugins;

/// <summary>
/// エディタ窓の上端に、プログラムの選択欄を出すかどうかの規則。
/// プラグインが自分の画面にプリセットのメニューを持っているかを示す印は、VST2 にも VST3 にもないので、形式で既定を決め、
/// 利用者が選んだ値があればそれに従う。
/// </summary>
public static class ProgramStrip
{
    /// <summary>選択欄を作れるか (利用者が出し入れできるか)。マルチティンバーの音色や、プログラムが 1 個以下のものは、選んでも意味がない。</summary>
    public static bool IsAvailable(bool programsArePresets, int programCount) => programsArePresets && programCount >= 2;

    /// <summary>
    /// 選択欄を出すか。userChoice は、そのプラグインで利用者が前に選んだ値 (null なら選んでいない)。
    /// 選んでいなければ、VST2 は出す (FinalMaster のように、ホストが一覧を出す前提のものがあるため)。
    /// VST3 は隠す (TDR Nova のように、自分の画面にプリセットのメニューを持つものが多いため)。
    /// CLAP も隠す (preset-discovery に対応するプラグインは、自分の画面にプリセットのブラウザーを持つものが多いため)。LV2 も CLAP に合わせて隠す。
    /// </summary>
    public static bool ShouldShow(string format, bool programsArePresets, int programCount, bool? userChoice)
    {
        if (!IsAvailable(programsArePresets, programCount)) return false;
        return userChoice ?? format is not ("VST3" or "CLAP" or "LV2");
    }
}
