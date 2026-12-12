// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using Tumiki.Vst2;

namespace Tumiki.Plugins;

/// <summary>VST2 のエディタ (effEditOpen) を IPluginEditor として扱う。</summary>
internal sealed class Vst2Editor : IPluginEditor
{
    readonly Vst2Plugin _plugin;
    bool _attached;

    public Vst2Editor(Vst2Plugin plugin)
    {
        _plugin = plugin;
        _plugin.EditorResizeRequested += OnResizeRequested;
    }

    public event Action<int, int>? Resized;

    void OnResizeRequested(int width, int height) => Resized?.Invoke(width, height);

    public (int Width, int Height) GetSize() => _plugin.GetEditorSize() ?? (400, 300);

    // VST2 には、利用者が窓を広げるための決まりがない。大きさはプラグインが決める。
    public bool CanResize => false;

    public void Attach(nint parentWindow, float scale)
    {
        _plugin.OpenEditor(parentWindow);
        _attached = true;
    }

    public void Detach()
    {
        if (!_attached) return;
        _attached = false;
        try { _plugin.CloseEditor(); } catch { }
    }

    public void SetSize(int width, int height) { }

    public (int Width, int Height) ConstrainSize(int width, int height) => (width, height);

    public void SetScale(float scale) { }

    public void Idle()
    {
        if (_attached) _plugin.EditorIdle();
    }

    public void Dispose()
    {
        _plugin.EditorResizeRequested -= OnResizeRequested;
        Detach();
    }
}
