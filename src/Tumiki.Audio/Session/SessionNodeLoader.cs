// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Text.Json.Nodes;
using Tumiki.Audio.Engine;
using Tumiki.Audio.Nodes;

namespace Tumiki.Audio.Session;

/// <summary>
/// ノードを種類に応じたスレッドで作り、結果を元の画面スレッドへ返す。
/// できたノードを採用するか、破棄するかは、現在のグラフを持つセッションが決める。
/// </summary>
internal sealed class SessionNodeLoader
{
    int _loading;

    public int LoadingCount => Volatile.Read(ref _loading);

    public void Start(SynchronizationContext context, NodeTypeInfo type, JsonObject settings, int sampleRate,
        Action<IAudioNode?, Exception?> complete)
    {
        Interlocked.Increment(ref _loading);
        void Complete(IAudioNode? node, Exception? error)
        {
            Interlocked.Decrement(ref _loading);
            complete(node, error);
        }

        // プラグインのエディタが、作ったスレッドのメッセージループに頼る場合がある。
        // 仮のノードを描いてから、同じ画面スレッドで作る。
        if (type.CreateOnUiThread?.Invoke(settings) == true)
        {
            context.Post(_ =>
            {
                var (node, error) = Create(type, settings, sampleRate);
                Complete(node, error);
            }, null);
            return;
        }
        _ = Task.Run(() =>
        {
            var (node, error) = Create(type, settings, sampleRate);
            context.Post(_ => Complete(node, error), null);
        });
    }

    static (IAudioNode? Node, Exception? Error) Create(NodeTypeInfo type, JsonObject settings, int sampleRate)
    {
        try
        {
            NodeFactoryContext.SampleRate = sampleRate;
            return (type.Create(settings), null);
        }
        catch (Exception ex)
        {
            return (null, ex);
        }
    }
}
