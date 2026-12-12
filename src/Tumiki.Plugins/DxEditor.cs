// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using Tumiki.Dx;

namespace Tumiki.Plugins;

/// <summary>
/// DirectX プラグインのプロパティページを IPluginEditor として扱う。
/// ページの大きさは決まっていて (GetPageInfo)、利用者が変えることも、倍率を伝えることもできない
/// (高い DPI の画面では、表示スケールの「system」で Windows に拡大させる)。
/// </summary>
internal sealed class DxEditor : IPluginEditor
{
    readonly DxPropertyPage _page;

    public DxEditor(DxPropertyPage page) => _page = page;

    /// <summary>ページを載せたあと、実際の大きさが GetPageInfo の大きさと違ったときに知らせる。</summary>
    public event Action<int, int>? Resized;

    public (int Width, int Height) GetSize() => (_page.Width, _page.Height);

    public bool CanResize => false;

    public void Attach(nint parentWindow, float scale)
    {
        if (_page.Attach(parentWindow)) Resized?.Invoke(_page.Width, _page.Height);
    }

    public void Detach()
    {
        try { _page.Detach(); } catch { }
    }

    public void SetSize(int width, int height)
    {
    }

    public (int Width, int Height) ConstrainSize(int width, int height) => (_page.Width, _page.Height);

    public void SetScale(float scale)
    {
    }

    /// <summary>ページが「値が変わった」と知らせてきたら、プラグインへ反映させる (Apply)。</summary>
    public void Idle() => _page.Idle();

    public void Dispose()
    {
        Detach();
        _page.Dispose();
    }
}
