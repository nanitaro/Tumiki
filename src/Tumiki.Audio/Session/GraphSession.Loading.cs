// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using Tumiki.Audio.Engine;
using Tumiki.Audio.Nodes;
using Tumiki.Core.Logging;
using Tumiki.Audio.Resources;

namespace Tumiki.Audio.Session;

public sealed partial class GraphSession
{
    // ---- 非同期の読み込み ----

    /// <summary>
    /// true にすると、作るのに時間がかかるノード (プラグイン) は、別のスレッドで読み込む。読み込み中は、何も出さない仮のノードを置く。
    /// 画面スレッドで作ったセッション (SynchronizationContext がある) でだけ働く。
    /// </summary>
    public bool AsyncLoading { get; set; }

    readonly SessionNodeLoader _nodeLoader = new();

    /// <summary>読み込み中のノードの数。</summary>
    public int LoadingCount => _nodeLoader.LoadingCount;

    /// <summary>読み込みが終わって、ノードが本物に入れ替わった。ポートが変わって外れた接続も渡す。</summary>
    public event EventHandler<NodeLoadedEventArgs>? NodeLoaded;

    void CompleteLoading(Guid id, PendingNode pending, IAudioNode? node, Exception? error)
    {
        // 読み込み中に、ノードが消されたり、作り直されたり、別のグラフに替わったりしていたら、できたノードは使わない
        if (!_nodes.TryGetValue(id, out var current) || !ReferenceEquals(current, pending) || Graph.FindNode(id) is not { } model)
        {
            node?.Dispose();
            if (node is ILargeMemoryNode) Engine.RequestMemoryReclaim();
            return;
        }
        if (node == null)
        {
            pending.Error = error?.Message ?? Strings.Session_LoadFailed;
            AppLog.Error("ノード", $"「{model.Name}」({model.TypeId}) を読み込めませんでした: {pending.Error}", error);
            LastError = string.Format(Strings.Session_NodeLoadFailed, model.Name, pending.Error);
            Changed?.Invoke(this, EventArgs.Empty);
            return;
        }

        // 読み込み中に設定が変わっていたら、いまの設定を反映する。反映できないときは、いまの設定で作り直す
        if (!node.TryApplySettings(model.Settings))
        {
            node.Dispose();
            NodeFactoryContext.SampleRate = IsRunning ? _format.SampleRate : Settings.SampleRate;
            node = NodeRegistry.Find(model.TypeId)!.Create(model.Settings);
        }

        var removed = SetNodePorts(Graph, model, node);
        _nodes[id] = node;
        WatchLatency(id, node);
        if (IsRunning)
        {
            node.Prepare(_format);
            (node as IDeviceNode)?.AttachDevices(_devices);
        }
        OnGraphChanged(devicesMayChange: node is IDeviceNode);
        Engine.Retire(pending);
        NodeLoaded?.Invoke(this, new NodeLoadedEventArgs(id, removed));
    }
}
