// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Windows.Interop;
using Tumiki.Bridge;
using Tumiki.PluginUi;
using Tumiki.Plugins;
using Tumiki.Plugins.Resources;

namespace Tumiki.PluginHost;

/// <summary>ブリッジ側のエディタ窓と、その通知を STA スレッドで管理する。</summary>
internal sealed class BridgeEditorController(Action<BridgeNotify, byte[]?> notify)
{
    readonly Action<BridgeNotify, byte[]?> _notify = notify;
    PluginEditorWindow? _window;

    public bool IsOpen => _window != null;

    public void Close() => _window?.Close();

    public string? Open(IPluginNode plugin, long ownerWindow, string? scaleMode, bool? showPrograms)
    {
        if (_window != null)
        {
            _window.Activate();
            return null;
        }
        if (!plugin.IsLoaded) return plugin.Error ?? Strings.Plugin_NotLoaded;
        var editor = plugin.CreateEditor();
        if (editor == null) return Strings.Plugin_NoEditor;

        var window = new PluginEditorWindow(plugin, editor, scaleMode, showPrograms);
        // 利用者が表示スケールやプログラムの選択欄を変えたら、本体に知らせる (本体が、プラグインごとに覚える)
        window.ScaleModeChanged += (_, mode) => _notify(BridgeNotify.EditorScaleChanged, System.Text.Encoding.UTF8.GetBytes(mode));
        window.ProgramStripChanged += (_, show) => _notify(BridgeNotify.ProgramStripChanged, [(byte)(show ? '1' : '0')]);
        // 本体の窓を親にして、本体の窓の上に出るようにする (別プロセスの窓でも、親子にできる)
        if (ownerWindow != 0) new WindowInteropHelper(window).Owner = (IntPtr)ownerWindow;
        window.Closed += (_, _) =>
        {
            _window = null;
            _notify(BridgeNotify.EditorClosed, null);
        };
        _window = window;
        window.Show();
        return null;
    }
}
