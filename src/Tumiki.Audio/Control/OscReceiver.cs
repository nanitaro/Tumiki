// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Net;
using System.Net.Sockets;

namespace Tumiki.Audio.Control;

/// <summary>OSC (UDP) を受け取る。受け取ったメッセージを、受信用のスレッドから <c>onMessage</c> へ渡す。</summary>
public sealed class OscReceiver : IDisposable
{
    // UdpClient は使わない。Close と Receive が重なると、中のソケットが null になって NullReferenceException が出て、
    // 受信スレッドの未処理の例外でアプリごと落ちる。Socket なら、閉じたあとの受信は ObjectDisposedException か SocketException になる
    readonly Socket _socket;
    readonly Action<OscMessage> _onMessage;
    readonly Thread _thread;
    volatile bool _disposed;

    /// <param name="port">受け取る UDP のポート。0 なら、OS が空いているものを選ぶ (テスト用。<see cref="Port"/> で分かる)。</param>
    /// <param name="allowRemote">ネットワークの、ほかの機器からも受け取るか。false なら、このパソコンの中 (ループバック) からだけ。</param>
    /// <exception cref="SocketException">ポートが使われているなど、受け取れないとき。</exception>
    public OscReceiver(int port, Action<OscMessage> onMessage, bool allowRemote = false)
    {
        _onMessage = onMessage;
        // 既定は、このパソコンの中からだけ (ネットワークへ開かない)。タブレットなどから使うときだけ、すべてのネットワークで受け取る
        var local = new IPEndPoint(allowRemote ? IPAddress.Any : IPAddress.Loopback, port);
        _socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        try
        {
            _socket.Bind(local);
        }
        catch
        {
            _socket.Dispose();
            throw;
        }
        _thread = new Thread(Loop) { Name = "OSC の受信", IsBackground = true };
        _thread.Start();
    }

    public int Port => ((IPEndPoint)_socket.LocalEndPoint!).Port;

    /// <summary>このパソコンの中からだけ受け取っているか (ネットワークへは開いていない)。</summary>
    public bool IsLoopbackOnly => IPAddress.IsLoopback(((IPEndPoint)_socket.LocalEndPoint!).Address);

    void Loop()
    {
        // UDP の 1 パケットは 64 KB に収まる。パーサは中身を写して返すので、使い回してよい
        var buffer = new byte[65536];
        EndPoint remote = new IPEndPoint(IPAddress.Any, 0);
        while (!_disposed)
        {
            try
            {
                var length = _socket.ReceiveFrom(buffer, ref remote);
                foreach (var message in OscParser.Parse(buffer.AsSpan(0, length))) _onMessage(message);
            }
            catch (SocketException) when (!_disposed)
            {
                // 送り先がなくなった通知 (ICMP) などで出ることがある。受信は続ける
            }
            catch (Exception ex) when (ex is ObjectDisposedException or SocketException)
            {
                break; // 閉じられた
            }
        }
    }

    public void Dispose()
    {
        _disposed = true;
        _socket.Close();
        _thread.Join(1000);
    }
}
