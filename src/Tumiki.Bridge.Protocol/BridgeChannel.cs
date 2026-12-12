// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Collections.Concurrent;
using System.Text;

namespace Tumiki.Bridge;

/// <summary>ブリッジの相手が、要求に失敗と答えた。</summary>
public sealed class BridgeException(string message) : Exception(message);

/// <summary>
/// 名前つきパイプの上の、要求と応答 (RPC) と通知。両側で同じものを使う。
/// フレーム: [種類 1 バイト][ID 4 バイト][操作 4 バイト][長さ 4 バイト][中身]。
/// パイプは PipeOptions.Asynchronous で開くこと (同期のハンドルだと、読んでいる間は書けなくなり、行き詰まる)。
/// </summary>
public sealed class BridgeChannel : IDisposable
{
    const byte KindRequest = 0;
    const byte KindResponse = 1;
    const byte KindError = 2;
    const byte KindNotify = 3;
    const int MaxPayload = 256 * 1024 * 1024;

    readonly Stream _stream;
    readonly object _writeLock = new();
    readonly ConcurrentDictionary<int, TaskCompletionSource<byte[]>> _pending = new();
    readonly Thread _reader;
    int _nextId;
    volatile bool _closed;

    public BridgeChannel(Stream stream)
    {
        _stream = stream;
        _reader = new Thread(ReadLoop) { IsBackground = true, Name = "ブリッジの受信" };
    }

    /// <summary>相手からの要求を処理する (操作, 中身) → 応答の中身。例外を投げると、失敗の応答になる。受信のスレッドで呼ばれる。</summary>
    public Func<int, byte[], byte[]>? RequestHandler { get; set; }

    /// <summary>相手からの通知を処理する (種類, 中身)。受信のスレッドで呼ばれる。</summary>
    public Action<int, byte[]>? NotificationHandler { get; set; }

    /// <summary>パイプが切れた (相手が終了した、など)。</summary>
    public event Action? Closed;

    public bool IsClosed => _closed;

    public void Start() => _reader.Start();

    /// <summary>要求を送って、応答を待つ。待ち時間を超えたら TimeoutException、相手が失敗と答えたら BridgeException。</summary>
    public byte[] Call(BridgeOp op, byte[] payload, TimeSpan timeout)
    {
        if (_closed) throw new IOException("ブリッジとの接続が切れています");
        var id = Interlocked.Increment(ref _nextId);
        var completion = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[id] = completion;
        try
        {
            Write(KindRequest, id, (int)op, payload);
            if (!completion.Task.Wait(timeout))
            {
                throw new TimeoutException($"ブリッジが {op} に答えません ({timeout.TotalSeconds:F0} 秒)");
            }
            return completion.Task.Result;
        }
        catch (AggregateException ex) when (ex.InnerException != null)
        {
            throw ex.InnerException;
        }
        finally
        {
            _pending.TryRemove(id, out _);
        }
    }

    public byte[] Call<T>(BridgeOp op, T request, TimeSpan timeout) => Call(op, BridgeJson.Write(request), timeout);

    public TResponse Call<TRequest, TResponse>(BridgeOp op, TRequest request, TimeSpan timeout) =>
        BridgeJson.Read<TResponse>(Call(op, BridgeJson.Write(request), timeout));

    /// <summary>通知を送る (応答は待たない)。切れていれば何もしない。</summary>
    public void Notify(BridgeNotify kind, byte[]? payload = null)
    {
        if (_closed) return;
        try { Write(KindNotify, 0, (int)kind, payload ?? []); }
        catch (IOException) { }
        catch (ObjectDisposedException) { }
    }

    void Write(byte kind, int id, int op, byte[] payload)
    {
        var header = new byte[13];
        header[0] = kind;
        BitConverter.TryWriteBytes(header.AsSpan(1), id);
        BitConverter.TryWriteBytes(header.AsSpan(5), op);
        BitConverter.TryWriteBytes(header.AsSpan(9), payload.Length);
        lock (_writeLock)
        {
            _stream.Write(header);
            if (payload.Length > 0) _stream.Write(payload);
            _stream.Flush();
        }
    }

    void ReadLoop()
    {
        var header = new byte[13];
        try
        {
            while (true)
            {
                ReadExactly(header);
                var kind = header[0];
                var id = BitConverter.ToInt32(header, 1);
                var op = BitConverter.ToInt32(header, 5);
                var length = BitConverter.ToInt32(header, 9);
                if (length < 0 || length > MaxPayload) throw new InvalidDataException($"不正な長さ: {length}");
                var payload = new byte[length];
                if (length > 0) ReadExactly(payload);
                Dispatch(kind, id, op, payload);
            }
        }
        catch (Exception)
        {
            // 相手が終了した・パイプが閉じられた
        }
        finally
        {
            Close();
        }
    }

    void ReadExactly(byte[] buffer)
    {
        var read = 0;
        while (read < buffer.Length)
        {
            var n = _stream.Read(buffer, read, buffer.Length - read);
            if (n <= 0) throw new EndOfStreamException();
            read += n;
        }
    }

    void Dispatch(byte kind, int id, int op, byte[] payload)
    {
        switch (kind)
        {
            case KindResponse:
                if (_pending.TryGetValue(id, out var ok)) ok.TrySetResult(payload);
                break;
            case KindError:
                if (_pending.TryGetValue(id, out var failed)) failed.TrySetException(new BridgeException(Encoding.UTF8.GetString(payload)));
                break;
            case KindNotify:
                try { NotificationHandler?.Invoke(op, payload); }
                catch { /* 通知の処理の失敗で、受信を止めない */ }
                break;
            case KindRequest:
                byte[] response;
                byte answerKind;
                try
                {
                    response = RequestHandler?.Invoke(op, payload) ?? throw new InvalidOperationException("要求を処理する仕組みがありません");
                    answerKind = KindResponse;
                }
                catch (Exception ex)
                {
                    response = Encoding.UTF8.GetBytes(ex.Message);
                    answerKind = KindError;
                }
                Write(answerKind, id, op, response);
                break;
        }
    }

    void Close()
    {
        if (_closed) return;
        _closed = true;
        foreach (var pending in _pending.Values) pending.TrySetException(new IOException("ブリッジとの接続が切れました"));
        try { Closed?.Invoke(); } catch { }
    }

    public void Dispose()
    {
        _closed = true;
        try { _stream.Dispose(); } catch { }
    }
}
