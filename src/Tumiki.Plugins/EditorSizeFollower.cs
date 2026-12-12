// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

namespace Tumiki.Plugins;

/// <summary>
/// エディタ窓の大きさを、プラグインに合わせるか、利用者に任せるかを決める (画面に依存しない判断の部分。窓は PluginEditorWindow)。
/// <list type="bullet">
/// <item>プラグインに合わせる状態 (既定): 窓をエディタの大きさにする。プラグインが大きさを変えるよう求めてきたら、窓を合わせる。</item>
/// <item>利用者が大きさを決めた状態 (縁のドラッグ・最大化。大きさを変えられるエディタだけ): エディタを窓いっぱいに広げ、その大きさをプラグインへ伝える。</item>
/// </list>
/// 大きさはすべて、プラグインのピクセル。
/// </summary>
public sealed class EditorSizeFollower
{
    /// <summary>
    /// 利用者の大きさをプラグインへ伝えてから、この時間のうちに届いたプラグインの大きさの変更は、その返事とみなして窓を合わせない
    /// (受け入れられる大きさに丸めて返すプラグインがあり、合わせると最大化が解けたり、ドラッグと追いかけっこになったりする)。
    /// </summary>
    public const long ReplyWindowMs = 500;

    (int Width, int Height)? _lastSize;
    long _lastSentAt = long.MinValue / 2; // 引き算で桁があふれないよう、半分にしておく
    bool _sizeMoving;

    /// <summary>利用者が大きさを決めた状態か。</summary>
    public bool UserSized { get; private set; }

    /// <summary>新しいエディタを載せた。プラグインに合わせる状態に戻す。</summary>
    public void Reset()
    {
        UserSized = false;
        _lastSize = null;
        _lastSentAt = long.MinValue / 2;
    }

    /// <summary>載せたあと、プラグインの大きさが落ち着いた。size はエディタの大きさ。</summary>
    public void Start((int Width, int Height) size) => _lastSize = size;

    /// <summary>
    /// プラグインが大きさを変えるよう求めてきた。窓を合わせるなら true (プラグインに合わせる状態に戻す)。
    /// 利用者が大きさを決めている間は、ドラッグ中と、こちらが伝えた大きさの返事は、無視する。
    /// </summary>
    public bool OnPluginSize(int width, int height, long nowMs)
    {
        if (width <= 0 || height <= 0) return false;
        if (UserSized && (_sizeMoving || _lastSize == (width, height) || nowMs - _lastSentAt < ReplyWindowMs)) return false;
        UserSized = false;
        _lastSize = (width, height);
        return true;
    }

    /// <summary>利用者が窓の縁を動かし始めた・最大化した。大きさを変えられるエディタなら、利用者が大きさを決めた状態にする。新たに切り替わったら true。</summary>
    public bool BeginUserSizing(bool canResize)
    {
        if (!canResize || UserSized) return false;
        UserSized = true;
        return true;
    }

    /// <summary>窓いっぱいに広げたエディタの大きさ (受け入れられる大きさに直したもの) を、プラグインへ伝えるべきなら true。</summary>
    public bool ShouldSendToPlugin(int width, int height, long nowMs)
    {
        if (!UserSized || width <= 0 || height <= 0 || _lastSize == (width, height)) return false;
        _lastSize = (width, height);
        _lastSentAt = nowMs;
        return true;
    }

    /// <summary>窓の移動・大きさの変更のループ (WM_ENTERSIZEMOVE 〜 WM_EXITSIZEMOVE) の中か。中ではプラグインの知らせで窓を合わせない。</summary>
    public void SetSizeMoving(bool moving) => _sizeMoving = moving;
}
