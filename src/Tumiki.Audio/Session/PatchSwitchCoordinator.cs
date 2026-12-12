// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

namespace Tumiki.Audio.Session;

/// <summary>
/// パッチの切り替えの手順 (画面に依存しないので、テストできる): エンジンが動いているときは、出力を短くフェードアウトし、切り替えて、フェードインする
/// (切り替えのときの、プチ音を防ぐ)。切り替えの途中に、別の切り替えが来たら、いまのが終わってから (最後の頼みだけを) 行う。
/// 画面スレッドから使う (<c>await</c> のあとも、同じスレッドで続く前提)。
/// </summary>
/// <param name="isRunning">エンジンが動いているか (止まっているときは、フェードしない)。</param>
/// <param name="fadeMs">フェードの長さ (ミリ秒)。0 ならフェードしない。</param>
/// <param name="fade">出力のゲインを、目標 (0〜1) へ、指定の長さで変える。</param>
/// <param name="switchNow">パッチを、すぐ切り替える (番号)。</param>
/// <param name="delay">指定のミリ秒を待つ (テストでは、すぐ終わるものにする)。</param>
public sealed class PatchSwitchCoordinator(Func<bool> isRunning, Func<int> fadeMs, Action<float, int> fade, Action<int> switchNow, Func<int, Task> delay)
{
    bool _switching;
    int _pending = -1;
    int _target = -1;

    /// <summary>切り替えの最中か (フェードの待ちを含む)。</summary>
    public bool IsSwitching => _switching;

    /// <summary>
    /// 最後に頼まれた切り替え先 (今の切り替えか、待っている頼みのうち、新しい方)。切り替え中でなければ null。
    /// 「次へ」を続けて踏んだとき、今の番号はまだ変わっていないので、これを基準にして、1 つずつ進める。
    /// </summary>
    public int? TargetIndex => _switching && _target >= 0 ? _target : null;

    public async Task SwitchAsync(int index)
    {
        if (_switching)
        {
            _pending = index; // いまの切り替えが終わってから、最後の頼みだけを行う
            _target = index;
            return;
        }
        _switching = true;
        _target = index;
        try
        {
            while (index >= 0)
            {
                _pending = -1;
                _target = index;
                var milliseconds = isRunning() ? Math.Max(0, fadeMs()) : 0;
                if (milliseconds > 0)
                {
                    fade(0f, milliseconds);
                    await delay(milliseconds + 10); // 無音になりきるまで (ブロックの長さの分も、余裕を見る)
                }
                try
                {
                    switchNow(index);
                }
                finally
                {
                    if (milliseconds > 0) fade(1f, milliseconds); // 切り替えに失敗しても、無音のままにはしない
                }
                index = _pending;
            }
        }
        finally
        {
            _switching = false;
            _pending = -1;
            _target = -1;
        }
    }
}
