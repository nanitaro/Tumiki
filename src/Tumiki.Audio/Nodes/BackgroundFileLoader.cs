// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

namespace Tumiki.Audio.Nodes;

/// <summary>
/// ファイルを別スレッドで読み、最後に頼まれた結果だけを反映する。
/// 完了通知と破棄を同じロックで順序づけ、破棄後や再読み込み後に古い結果を書き戻さない。
/// 音声処理からは呼ばない。
/// </summary>
internal sealed class BackgroundFileLoader : IDisposable
{
    readonly object _gate = new();
    CancellationTokenSource? _current;
    bool _disposed;

    public Task Start<T>(Action starting, Func<CancellationToken, T?> read, Action<T> complete, Action<Exception> failed) where T : class
    {
        lock (_gate)
        {
            if (_disposed) return Task.CompletedTask;
            _current?.Cancel();
            var request = new CancellationTokenSource();
            _current = request;
            starting();
            return Task.Run(() => Load(request, read, complete, failed));
        }
    }

    void Load<T>(CancellationTokenSource request, Func<CancellationToken, T?> read, Action<T> complete, Action<Exception> failed) where T : class
    {
        var token = request.Token;
        try
        {
            token.ThrowIfCancellationRequested();
            var result = read(token);
            lock (_gate)
            {
                if (!_disposed && ReferenceEquals(_current, request) && result != null) complete(result);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            lock (_gate)
            {
                if (!_disposed && ReferenceEquals(_current, request)) failed(ex);
            }
        }
        finally
        {
            lock (_gate)
            {
                if (ReferenceEquals(_current, request)) _current = null;
            }
            request.Dispose();
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _disposed = true;
            _current?.Cancel();
        }
    }
}
