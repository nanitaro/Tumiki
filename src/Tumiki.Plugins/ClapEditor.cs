// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using Tumiki.Clap;

namespace Tumiki.Plugins;

/// <summary>
/// CLAP のエディタ (clap.gui の埋め込みの窓) を IPluginEditor として扱う。
/// 大きさを問い合わせるには、先にエディタを作っておく必要があるので、作った時点で gui.create を呼ぶ。
/// 外すとき (Detach) は、親の窓が壊される前に、エディタも壊す (親だけが消えると、プラグインが消えた窓を持ったままになる)。
/// </summary>
internal sealed class ClapEditor : IPluginEditor
{
    readonly ClapPlugin _plugin;
    bool _created;
    bool _attached;

    public ClapEditor(ClapPlugin plugin)
    {
        _plugin = plugin;
        _created = plugin.GuiCreate();
        if (!_created) throw new InvalidOperationException("CLAP のエディタを作れませんでした");
        _plugin.GuiResizeRequested += OnResizeRequested;
    }

    public event Action<int, int>? Resized;

    void OnResizeRequested(int width, int height) => Resized?.Invoke(width, height);

    public (int Width, int Height) GetSize() => (_created ? _plugin.GuiGetSize() : null) ?? (400, 300);

    public bool CanResize => _created && _plugin.GuiCanResize;

    public void Attach(nint parentWindow, float scale)
    {
        if (!_created && !(_created = _plugin.GuiCreate())) return;
        // 倍率は、親に載せる前に伝える (載せたあとでは、大きさを直さないプラグインがある)。窓が倍率を見るプラグインは false を返す
        _plugin.GuiSetScale(scale);
        _plugin.GuiSetParent(parentWindow);
        _plugin.GuiShow();
        _attached = true;
    }

    public void Detach()
    {
        if (_attached)
        {
            _attached = false;
            try { _plugin.GuiHide(); } catch { }
        }
        if (_created)
        {
            _created = false;
            try { _plugin.GuiDestroy(); } catch { }
        }
    }

    public void SetSize(int width, int height)
    {
        try { _plugin.GuiSetSize(width, height); } catch { }
    }

    public (int Width, int Height) ConstrainSize(int width, int height) => _created ? _plugin.GuiAdjustSize(width, height) : (width, height);

    public void SetScale(float scale)
    {
        try { _plugin.GuiSetScale(scale); } catch { }
    }

    /// <summary>画面スレッドのないときのために、プラグインからの頼み (タイマーなど) をここでも処理する。</summary>
    public void Idle() => _plugin.PumpMainThread();

    public void Dispose()
    {
        _plugin.GuiResizeRequested -= OnResizeRequested;
        Detach();
    }
}
