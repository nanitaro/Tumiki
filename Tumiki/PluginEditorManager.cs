// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Windows;
using Tumiki.Plugins;
using Tumiki.PluginUi;
using Tumiki.Views;
using Tumiki.Resources;

namespace Tumiki;

/// <summary>開いているプラグインのエディタ窓と汎用エディタの窓を、ノードごとにそれぞれ 1 つだけ管理する。</summary>
public sealed class PluginEditorManager
{
    readonly Dictionary<Guid, PluginEditorWindow> _windows = [];
    readonly Dictionary<Guid, IRemoteEditorNode> _remote = [];
    readonly Dictionary<Guid, GenericEditorWindow> _generic = [];
    readonly EditorScaleStore _scales = new();
    readonly ProgramStripStore _strips = new();

    // パフォーマンス画面の区画が、エディタを埋め込んでいるノード。同じプラグインのエディタは、同時に 1 か所だけ
    readonly HashSet<Guid> _embedded = [];

    /// <summary>
    /// エディタの窓や埋め込みを、いったん外してほしい (ノードの破棄・作り直しの前)。null は「すべて」。
    /// パフォーマンス画面の区画が受けて、エディタを返す (ノードが残っていれば、次の更新で、また埋め込む)。
    /// </summary>
    public event Action<Guid?>? EmbeddedCloseRequested;

    /// <summary>パフォーマンス画面に埋め込まれているエディタを、前に出してほしい (通常のエディタ窓を開こうとしたとき)。</summary>
    public event Action<Guid>? EmbeddedActivationRequested;

    /// <summary>ノードの汎用エディタの窓で覚えている大きさ (プロジェクトに保存したもの)。null は、初期の大きさで開く。</summary>
    public Func<Guid, Size?>? GetGenericEditorSize { get; set; }

    /// <summary>利用者が汎用エディタの窓の大きさを変えた (プロジェクトに覚えてもらう)。</summary>
    public Action<Guid, Size>? GenericEditorResized { get; set; }

    public bool IsEmbedded(Guid id) => _embedded.Contains(id);

    /// <summary>通常のエディタ窓 (本体の中のプラグイン) が開いているか。埋め込みは、これが閉じてから。</summary>
    public bool IsWindowOpen(Guid id) => _windows.ContainsKey(id);

    /// <summary>
    /// そのプラグインで覚えている表示スケール (<see cref="EditorScale"/> の値)。通常のエディタ窓と同じ値で、共有する。
    /// </summary>
    public string GetScaleMode(IPluginNode node) => EditorScale.Normalize(_scales.Get(EditorScaleStore.KeyOf(node)));

    /// <summary>表示スケールを覚える (通常のエディタ窓と共有。次に開くエディタから効く)。「自動」は、ファイルに残さない。</summary>
    public void SetScaleMode(IPluginNode node, string mode) => _scales.Set(EditorScaleStore.KeyOf(node), mode);

    /// <summary>
    /// パフォーマンス画面の区画に埋め込むエディタを作る。表示スケールは、そのプラグインで覚えている値 (通常のエディタ窓と共有)。
    /// 「system」は、エディタを DPI 非対応の子窓として作り、Windows に拡大させる (呼ぶ側の窓が、ハンドルを作る前に、スレッドの DPI の扱いを「混在」にしていること)。
    /// 作れなければ null。作れたら、<see cref="ReleaseEmbedded"/> で返すまで、通常のエディタ窓は開かない。
    /// </summary>
    /// <returns>PixelScale: プラグインのピクセルを、画面の単位 (DIP) にするための割り算の数 (「system」では、拡大を Windows に任せるので 1)。</returns>
    public (IPluginEditor Editor, PluginEditorHost Host, float PixelScale)? Embed(Guid id, IPluginNode node, float dpi)
    {
        if (node is IRemoteEditorNode || _embedded.Contains(id) || _windows.ContainsKey(id) || !node.IsLoaded) return null;
        var editor = node.CreateEditor();
        if (editor == null) return null;
        var mode = GetScaleMode(node);
        var system = mode == EditorScale.System;
        // 倍率を固定にしている・Windows に拡大させるときは、画面の倍率を伝えない (通常のエディタ窓と同じ)
        var scale = system ? 1f : EditorScale.TryGetFixed(mode, out var fixedScale) ? fixedScale : dpi;
        var host = new PluginEditorHost(editor, scale, unaware: system);
        _embedded.Add(id);
        return (editor, host, system ? 1f : dpi);
    }

    /// <summary>埋め込んだエディタを返す。ホストを先に外して (エディタを Detach して) から、ノードに返す。</summary>
    public void ReleaseEmbedded(Guid id, IPluginNode node, IPluginEditor editor, PluginEditorHost host)
    {
        host.Dispose();
        node.ReleaseEditor(editor);
        _embedded.Remove(id);
    }

    /// <summary>エディタを開く。すでに開いていれば前に出す。開けなかった理由があれば返す。</summary>
    public string? Open(Guid id, IPluginNode node)
    {
        var scaleKey = EditorScaleStore.KeyOf(node);

        // パフォーマンス画面が、すでにエディタを埋め込んでいる。同じエディタは、同時に 1 か所だけなので、そちらを前に出す
        if (_embedded.Contains(id))
        {
            EmbeddedActivationRequested?.Invoke(id);
            return Strings.Editor_ShownInPerformance;
        }

        // 別プロセス (ブリッジ) のプラグインは、窓もあちら側で作る。こちらは、本体の窓を親として渡すだけ
        if (node is IRemoteEditorNode remote)
        {
            if (!node.IsLoaded) return node.Error ?? Strings.Common_PluginNotLoaded;
            var owner = Application.Current.MainWindow is { } main ? new System.Windows.Interop.WindowInteropHelper(main).Handle : 0;
            var error = remote.OpenEditorWindow(owner, _scales.Get(scaleKey), _strips.Get(scaleKey));
            if (error == null && _remote.TryAdd(id, remote))
            {
                // 表示スケールと選択欄の変更は、ブリッジの窓から通知される。プラグインごとに覚える
                Action<string> scaleChanged = mode => _scales.Set(scaleKey, mode);
                Action<bool> stripChanged = show => _strips.Set(scaleKey, show);
                EventHandler closed = null!;
                closed = (_, _) =>
                {
                    remote.EditorWindowClosed -= closed;
                    remote.EditorScaleChanged -= scaleChanged;
                    remote.ProgramStripChanged -= stripChanged;
                    Application.Current.Dispatcher.BeginInvoke(() => _remote.Remove(id));
                };
                remote.EditorWindowClosed += closed;
                remote.EditorScaleChanged += scaleChanged;
                remote.ProgramStripChanged += stripChanged;
            }
            return error;
        }

        if (_windows.TryGetValue(id, out var existing))
        {
            existing.Activate();
            return null;
        }
        if (!node.IsLoaded) return node.Error ?? Strings.Common_PluginNotLoaded;

        var editor = node.CreateEditor();
        if (editor == null) return Strings.Common_NoEditor;

        var window = new PluginEditorWindow(node, editor, _scales.Get(scaleKey), _strips.Get(scaleKey)) { Owner = Application.Current.MainWindow };
        window.ScaleModeChanged += (_, mode) => _scales.Set(scaleKey, mode);
        window.ProgramStripChanged += (_, show) => _strips.Set(scaleKey, show);
        _windows[id] = window;
        EventHandler onReloaded = (_, _) => Application.Current.Dispatcher.BeginInvoke(() => Close(id));
        node.Reloaded += onReloaded;
        window.Closed += (_, _) =>
        {
            node.Reloaded -= onReloaded;
            _windows.Remove(id);
        };
        window.Show();
        return null;
    }

    /// <summary>
    /// 汎用エディタ (パラメータの一覧) を開く。すでに開いていれば前に出す。開けなかった理由があれば返す。
    /// 本体の窓で、パラメータの読み書きだけを使うので、ブリッジのプラグインでも、こちらで窓を作る。
    /// </summary>
    public string? OpenGeneric(Guid id, IPluginNode node)
    {
        if (_generic.TryGetValue(id, out var existing))
        {
            if (ReferenceEquals(existing.Node, node))
            {
                if (existing.WindowState == WindowState.Minimized) existing.WindowState = WindowState.Normal;
                existing.Activate();
                return null;
            }
            // ノードが作り直されていた (設定の変更など)。古いノードの窓は閉じて、開き直す
            existing.Close();
        }
        if (!node.IsLoaded) return node.Error ?? Strings.Common_PluginNotLoaded;

        var window = new GenericEditorWindow(node, GetGenericEditorSize?.Invoke(id)) { Owner = Application.Current.MainWindow };
        window.UserResized += (_, size) => GenericEditorResized?.Invoke(id, size);
        _generic[id] = window;
        EventHandler onReloaded = (_, _) => Application.Current.Dispatcher.BeginInvoke(() => window.Close());
        node.Reloaded += onReloaded;
        window.Closed += (_, _) =>
        {
            node.Reloaded -= onReloaded;
            if (_generic.TryGetValue(id, out var current) && ReferenceEquals(current, window)) _generic.Remove(id);
        };
        window.Show();
        return null;
    }

    public bool IsOpen(Guid id) => _windows.ContainsKey(id) || _remote.ContainsKey(id);

    /// <summary>エディタ (プラグインの画面と、汎用エディタ) が開いているノードの ID。「変更あり」の見張りが使う。</summary>
    public IReadOnlyCollection<Guid> OpenIds => [.. _windows.Keys.Concat(_remote.Keys).Concat(_generic.Keys).Distinct()];

    public void Close(Guid id)
    {
        EmbeddedCloseRequested?.Invoke(id);
        if (_windows.TryGetValue(id, out var window)) window.Close();
        if (_remote.Remove(id, out var remote)) remote.CloseEditorWindow();
        if (_generic.TryGetValue(id, out var generic)) generic.Close();
    }

    public void CloseAll()
    {
        EmbeddedCloseRequested?.Invoke(null);
        foreach (var window in _windows.Values.ToList()) window.Close();
        foreach (var id in _remote.Keys.ToList()) Close(id);
        foreach (var window in _generic.Values.ToList()) window.Close();
    }
}
