// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using Tumiki.Lv2;

namespace Tumiki.Plugins;

/// <summary>
/// LV2 の専用画面 (ui:WindowsUI) を IPluginEditor として扱う。
/// LV2 の画面は、親の窓に載せて作るまで大きさが分からないので、載せてから <see cref="Resized"/> で知らせる。
/// </summary>
/// <param name="pluginForUi">
/// 画面を載せる直前に呼ぶ。今の DPI の扱いに合うプラグインを返す (合わなければ、ノードが作り直す。<see cref="Lv2Node"/> の PluginForUi)。
/// </param>
internal sealed class Lv2Editor(Lv2Plugin plugin, Func<Lv2Plugin?> pluginForUi, Action deliverMessages) : IPluginEditor
{
    Lv2Plugin _plugin = plugin;
    Lv2Ui? _ui;
    (int Width, int Height) _size = (400, 300);

    public event Action<int, int>? Resized;

    public (int Width, int Height) GetSize()
    {
        if (_ui?.GetSize() is { } size) _size = size;
        return _size;
    }

    public bool CanResize => _plugin.Info.Ui?.CanResize ?? false;

    public void Attach(nint parentWindow, float scale)
    {
        Detach();
        _plugin = pluginForUi() ?? throw new InvalidOperationException("プラグインが読み込まれていません");
        _ui = _plugin.OpenUi(parentWindow, scale > 0 ? scale : 1);
        _ui.SizeRequested += OnSizeRequested;
        var (width, height) = GetSize();
        Resized?.Invoke(width, height);
    }

    void OnSizeRequested(int width, int height)
    {
        _size = (width, height);
        Resized?.Invoke(width, height);
    }

    public void Detach()
    {
        if (_ui is not { } ui) return;
        _ui = null;
        ui.SizeRequested -= OnSizeRequested;
        try { _plugin.CloseUi(); } catch { }
    }

    public void SetSize(int width, int height) => _ui?.SetSize(width, height);

    public (int Width, int Height) ConstrainSize(int width, int height) => CanResize ? (width, height) : GetSize();

    /// <summary>倍率は、画面を作るときのオプション (ui:scaleFactor) でだけ伝える。</summary>
    public void SetScale(float scale)
    {
    }

    public void Idle()
    {
        if (_ui is not { } ui) return;
        ui.Idle();
        // エンジンが止まっていると、画面で変えたことがプラグインに届かないので、ここで渡す
        if (_plugin.HasPendingMessages && !_plugin.ProcessedRecently) deliverMessages();
    }

    public void Dispose() => Detach();
}
