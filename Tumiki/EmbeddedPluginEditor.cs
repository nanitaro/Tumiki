// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using Tumiki.Plugins;
using Tumiki.PluginUi;

namespace Tumiki;

/// <summary>埋め込んだエディタのサイズ通知と解放を管理する。画面の木から外してから Dispose する。</summary>
internal sealed class EmbeddedPluginEditor : IDisposable
{
    readonly PluginEditorManager _owner;
    readonly Guid _id;
    readonly IPluginEditor _editor;
    readonly float _pixelScale;
    bool _disposed;

    public EmbeddedPluginEditor(PluginEditorManager owner, Guid id, IPluginNode node, IPluginEditor editor, PluginEditorHost host, float pixelScale)
    {
        _owner = owner;
        _id = id;
        Node = node;
        _editor = editor;
        Host = host;
        _pixelScale = pixelScale;
        var size = editor.GetSize();
        Resize(size.Width, size.Height);
        editor.Resized += Resize;
    }

    public IPluginNode Node { get; }

    public PluginEditorHost Host { get; }

    public event EventHandler? SizeChanged;

    public void Idle() => _editor.Idle();

    void Resize(int width, int height)
    {
        Host.Width = width / _pixelScale;
        Host.Height = height / _pixelScale;
        SizeChanged?.Invoke(this, EventArgs.Empty);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _editor.Resized -= Resize;
        _owner.ReleaseEmbedded(_id, Node, _editor, Host);
    }
}
