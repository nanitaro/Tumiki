// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Collections.Concurrent;
using System.Net.Sockets;
using Tumiki.Audio.Devices;
using Tumiki.Audio.Engine;
using Tumiki.Core.Devices;
using Tumiki.Core.Project;
using Tumiki.Audio.Resources;

namespace Tumiki.Audio.Control;

/// <summary>
/// 外部操作 (MIDI の割り当てと OSC) の窓口。オーディオスレッドや受信スレッドは、セッションを直接触らず、ここへ貯めるだけにする。
/// 画面スレッドが <see cref="Pump"/> を短い間隔で呼び、貯まった操作を、<c>apply</c> (セッションの処理) へ渡す。
/// </summary>
public sealed class ExternalControl(Func<ControlCommand, bool> apply) : IDisposable
{
    /// <summary>OSC の未処理の操作の上限。大量送信でメモリが増え続けないようにする。</summary>
    public const int MaxPendingOsc = 1024;

    /// <summary>画面スレッドが 1 回の <see cref="Pump"/> で取り出す OSC の操作の上限。</summary>
    public const int MaxOscPerPump = 128;

    readonly ConcurrentQueue<ControlCommand> _osc = new();
    int _oscPending;
    long _oscDropped;
    readonly List<(MidiDeviceRef Device, MidiControlRing Ring)> _rings = [];
    ControlSettings _settings = new();
    OscReceiver? _receiver;
    int _oscPort;
    bool _oscRemote;
    Action<MidiDeviceRef, int, ControlSource, int>? _learn;
    string? _lastAddress;

    /// <summary>OSC を受け取れなかった理由 (ポートが使われているなど)。受け取れているか、使わないなら null。</summary>
    public string? OscError { get; private set; }

    /// <summary>OSC を受け取っているか。</summary>
    public bool OscListening => _receiver != null;

    /// <summary>キューが満杯で捨てた OSC の操作の累計 (画面の確認用)。</summary>
    public long OscDropped => Interlocked.Read(ref _oscDropped);

    /// <summary>OSC で、最後に受け取ったアドレス (画面の確認用)。</summary>
    public string? LastOscAddress => Volatile.Read(ref _lastAddress);

    /// <summary>OSC の受け取りを、実際に開いているポート (開いていなければ 0)。</summary>
    public int OscActivePort => _receiver?.Port ?? 0;

    /// <summary>OSC を、このパソコンの中からだけ受け取っているか (開いていなければ false)。</summary>
    public bool OscLoopbackOnly => _receiver?.IsLoopbackOnly ?? false;

    /// <summary>設定を反映する。OSC は、オン / オフとポートの変更に合わせて、受け取りを開き直す (エンジンが動いていなくても動く)。</summary>
    public void Configure(ControlSettings settings)
    {
        _settings = settings;
        var wantPort = settings.OscEnabled ? settings.OscPort : -1;
        if (wantPort == _oscPort && settings.OscAllowRemote == _oscRemote && (wantPort < 0 || _receiver != null)) return;
        _receiver?.Dispose();
        _receiver = null;
        OscError = null;
        _oscPort = wantPort;
        _oscRemote = settings.OscAllowRemote;
        if (wantPort < 0) return;
        try
        {
            _receiver = new OscReceiver(settings.OscPort, OnOsc, settings.OscAllowRemote);
        }
        catch (Exception ex) when (ex is SocketException or ArgumentOutOfRangeException)
        {
            OscError = string.Format(Strings.Control_OscFailed, settings.OscPort, ex.Message);
        }
    }

    void OnOsc(OscMessage message)
    {
        Volatile.Write(ref _lastAddress, message.Address);
        if (OscMapping.Translate(message) is { } command) Enqueue(command);
    }

    /// <summary>
    /// 操作を貯める (受信スレッドから)。テストからも使う。
    /// 未処理が <see cref="MaxPendingOsc"/> 件に達していたら、新しい操作を捨てる (受信スレッドは待たない)。
    /// </summary>
    internal void Enqueue(ControlCommand command)
    {
        // 先に数を増やしてから確かめる (確かめてから足すと、複数のスレッドが同時に通り抜けて上限を超える)
        if (Interlocked.Increment(ref _oscPending) > MaxPendingOsc)
        {
            Interlocked.Decrement(ref _oscPending);
            Interlocked.Increment(ref _oscDropped);
            return;
        }
        _osc.Enqueue(command);
    }

    /// <summary>デバイスの MIDI を貯めるリングを足す (タップを作るときと、テストで使う)。</summary>
    internal MidiControlRing AddRing(MidiDeviceRef device)
    {
        var ring = new MidiControlRing();
        _rings.Add((device, ring));
        return ring;
    }

    /// <summary>割り当てに使う MIDI 入力のデバイス (重複なし)。エンジンを開始するときに、開いてもらう。</summary>
    public static IEnumerable<MidiDeviceRef> DevicesOf(ControlSettings settings) =>
        settings.Bindings.Where(b => b.Device != null).Select(b => b.Device!).DistinctBy(d => (d.Api, d.Id));

    /// <summary>エンジンのタップを作る (割り当てのデバイスごとに 1 つ)。開けていないデバイスは、飛ばす。</summary>
    internal IEngineTap[] CreateTaps(DeviceSet devices)
    {
        _rings.Clear();
        var taps = new List<IEngineTap>();
        foreach (var device in DevicesOf(_settings))
        {
            if (devices.GetMidiInput(device) is not { } buffer) continue;
            taps.Add(new ExternalControlTap(buffer, AddRing(device)));
        }
        return [.. taps];
    }

    /// <summary>エンジンが止まったとき。タップを捨てる。</summary>
    internal void ReleaseTaps() => _rings.Clear();

    /// <summary>
    /// 次に動かした CC (またはノートオン) を覚える頼みをする。覚えたら、1 度だけ呼んで、頼みを終える。
    /// 覚えられるのは、割り当ての行にあるデバイス (エンジンが動いて、開いているもの) の MIDI だけ。
    /// </summary>
    public void BeginLearn(Action<MidiDeviceRef, int, ControlSource, int> onLearned) => _learn = onLearned;

    public void CancelLearn() => _learn = null;

    public bool IsLearning => _learn != null;

    /// <summary>
    /// 貯まった MIDI と OSC を、操作にして、<c>apply</c> へ渡す (画面スレッド)。ゲインとテンポは、同じ対象への続けての変更を、最後の 1 つにまとめる。
    /// 渡した (そして、効いた) 数を返す。
    /// </summary>
    public int Pump()
    {
        List<ControlCommand>? commands = null;

        foreach (var (device, ring) in _rings)
        {
            while (ring.TryRead(out var e))
            {
                if (_learn is { } learn && TryLearn(e, out var channel, out var source, out var number))
                {
                    _learn = null;
                    learn(device, channel, source, number);
                    continue;
                }
                foreach (var binding in _settings.Bindings)
                {
                    if (binding.Device is not { } d || d.Api != device.Api || d.Id != device.Id) continue;
                    if (MidiControlMapper.Map(binding, e.Status, e.Data1, e.Data2) is { } command) (commands ??= []).Add(command);
                }
            }
        }
        // 1 回に取り出す数を区切る。残りは次の更新 (20 ms 後) に回し、画面スレッドを長く止めない
        for (var taken = 0; taken < MaxOscPerPump && _osc.TryDequeue(out var oscCommand); taken++)
        {
            Interlocked.Decrement(ref _oscPending);
            (commands ??= []).Add(oscCommand);
        }
        if (commands == null) return 0;

        var applied = 0;
        foreach (var command in Coalesce(commands))
            if (apply(command)) applied++;
        return applied;
    }

    /// <summary>ゲインとテンポは、同じ対象への続けての変更を、最後の 1 つだけにする。ほかは、順序もそのまま全部。</summary>
    static IEnumerable<ControlCommand> Coalesce(List<ControlCommand> commands)
    {
        var lastValue = new Dictionary<(ControlKind, Guid?, string?), int>();
        for (int i = 0; i < commands.Count; i++)
        {
            var c = commands[i];
            if (c.Kind is ControlKind.Gain or ControlKind.Tempo) lastValue[(c.Kind, c.NodeId, c.NodeName?.ToLowerInvariant())] = i;
        }
        for (int i = 0; i < commands.Count; i++)
        {
            var c = commands[i];
            if (c.Kind is ControlKind.Gain or ControlKind.Tempo && lastValue[(c.Kind, c.NodeId, c.NodeName?.ToLowerInvariant())] != i) continue;
            yield return c;
        }
    }

    static bool TryLearn(MidiControlEvent e, out int channel, out ControlSource source, out int number)
    {
        channel = (e.Status & 0x0F) + 1;
        number = e.Data1;
        source = ControlSource.Cc;
        switch (e.Status & 0xF0)
        {
            case 0xB0:
                return true;
            case 0x90 when e.Data2 > 0:
                source = ControlSource.Note;
                return true;
            default:
                return false;
        }
    }

    public void Dispose()
    {
        _receiver?.Dispose();
        _receiver = null;
    }
}
