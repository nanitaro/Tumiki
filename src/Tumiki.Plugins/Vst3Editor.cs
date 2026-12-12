// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using NAudio.Vst3;

namespace Tumiki.Plugins;

/// <summary>VST3 のエディタ (IPlugView) を IPluginEditor として扱う。</summary>
internal sealed class Vst3Editor : IPluginEditor
{
    readonly Vst3PluginView _view;

    public Vst3Editor(Vst3PluginView view)
    {
        _view = view;
        _view.Resized += OnResized;
    }

    public event Action<int, int>? Resized;

    void OnResized(object? sender, Vst3ViewSize size) => Resized?.Invoke(size.Width, size.Height);

    public (int Width, int Height) GetSize()
    {
        var size = _view.GetSize();
        return (size.Width, size.Height);
    }

    public bool CanResize => _view.CanResize();

    public void Attach(nint parentWindow, float scale) => _view.AttachTo(parentWindow, scale);

    public void Detach()
    {
        try { _view.Detach(); } catch { }
    }

    public void SetSize(int width, int height)
    {
        try { _view.SetSize(width, height); } catch { }
    }

    public (int Width, int Height) ConstrainSize(int width, int height)
    {
        var size = _view.CheckSizeConstraint(width, height);
        return (size.Width, size.Height);
    }

    public void SetScale(float scale)
    {
        try { _view.SetContentScaleFactor(scale); } catch { }
    }

    public void Idle() { }

    public void Dispose()
    {
        _view.Resized -= OnResized;
        _view.Dispose();
    }
}
