// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using Tumiki.Audio.Engine;
using Tumiki.Bridge;
using Tumiki.Core.Graph;
using MidiMessage = Tumiki.Audio.Engine.MidiMessage;

namespace Tumiki.PluginHost;

/// <summary>共有メモリ・通知イベントと、音声処理専用スレッドの寿命をまとめる。</summary>
internal sealed class BridgeAudioWorker : IDisposable
{
    readonly IAudioNode _node;
    ProcessContext _context = null!;
    BridgeShm _shm = null!;
    EventWaitHandle _request = null!;
    EventWaitHandle _response = null!;
    Thread? _audioThread;
    volatile bool _stop;
    bool _disposed;
    int _sampleRate;

    public int SampleRate
    {
        get => _sampleRate;
        set => _sampleRate = value;
    }

    public BridgeAudioWorker(string session, IAudioNode node, int capacity, int sampleRate)
    {
        _node = node;
        _sampleRate = sampleRate;
        var ports = node.Ports;
        int Count(PortKind kind, PortDirection direction) => ports.Count(p => p.Kind == kind && p.Direction == direction);
        var audioIn = Count(PortKind.Audio, PortDirection.Input);
        var audioOut = Count(PortKind.Audio, PortDirection.Output);
        var midiIn = Count(PortKind.Midi, PortDirection.Input);
        var midiOut = Count(PortKind.Midi, PortDirection.Output);
        try
        {
            // 共有メモリと、名前つきイベントを作って、音の処理のスレッドを始める。本体は、この応答を受け取ってから開く
            _shm = new BridgeShm(BridgeNames.Shm(session), audioIn, audioOut, capacity, create: true);
            _request = new EventWaitHandle(false, EventResetMode.AutoReset, BridgeNames.Request(session));
            _response = new EventWaitHandle(false, EventResetMode.AutoReset, BridgeNames.Response(session));
            _context = new ProcessContext(audioIn, audioOut, midiIn, midiOut, capacity) { SampleRate = sampleRate };
            _audioThread = new Thread(AudioLoop) { Name = "ブリッジの音の処理", Priority = ThreadPriority.Highest, IsBackground = true };
            _audioThread.Start();
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    /// <summary>
    /// 本体が 1 ブロックを頼むたびに: 共有メモリの入力と MIDI を読み、ノードで処理して、出力と MIDI を書き戻す。
    /// 処理に失敗しても (ノードが例外を出しても) 応答は必ず返す (本体を待たせない)。
    /// </summary>
    void AudioLoop()
    {
        var shm = _shm!;
        var request = _request!;
        var response = _response!;
        var context = _context!;
        var node = _node!;
        var latency = node as ILatencyNode;

        while (!_stop)
        {
            if (!request.WaitOne(500)) continue;
            if (_stop) break;

            var sequence = shm.RequestSeq;
            var frames = Math.Clamp(shm.Frames, 0, shm.Capacity);
            context.Frames = frames;
            context.SampleRate = _sampleRate;
            var (tempo, samples, ppq, playing, numerator, denominator) = shm.ReadTransport();
            context.Transport = new TransportState(tempo, Math.Max(1, numerator), Math.Max(1, denominator), playing, samples, ppq);

            for (int i = 0; i < context.AudioInputs.Length && i < shm.InputChannels; i++)
                shm.Input(i).Slice(0, frames).CopyTo(context.AudioInputs[i]);
            foreach (var output in context.AudioOutputs) output.AsSpan(0, frames).Clear();
            foreach (var output in context.MidiOutputs) output.Clear();
            if (context.MidiInputs.Length > 0)
            {
                var midi = context.MidiInputs[0];
                foreach (var port in context.MidiInputs) port.Clear();
                var incoming = shm.MidiIn;
                var count = Math.Min(shm.MidiInCount, BridgeShm.MaxMidi);
                for (int i = 0; i < count; i++)
                {
                    // ポートの番号で、そのポートの MIDI 入力に振り分ける (ポートがなければ、最初のポートへ)
                    var target = incoming[i].Port < context.MidiInputs.Length ? context.MidiInputs[incoming[i].Port] : midi;
                    if (incoming[i].Status == MidiMessage.SysExStatus) target.AddSysEx(incoming[i].Offset, BridgeSysEx.Read(shm.SysExIn, incoming[i].SysExPosition));
                    else target.Add(new MidiMessage(incoming[i].Offset, incoming[i].Status, incoming[i].Data1, incoming[i].Data2));
                }
            }

            try
            {
                node.Process(context);
                shm.Status = 0;
            }
            catch
            {
                shm.Status = 1;
                foreach (var output in context.AudioOutputs) output.AsSpan(0, frames).Clear();
                foreach (var output in context.MidiOutputs) output.Clear();
            }

            for (int i = 0; i < context.AudioOutputs.Length && i < shm.OutputChannels; i++)
                context.AudioOutputs[i].AsSpan(0, frames).CopyTo(shm.Output(i));
            var outgoing = shm.MidiOut;
            var outCount = 0;
            if (context.MidiOutputs.Length > 0)
            {
                var produced = context.MidiOutputs[0];
                var sysExOut = shm.SysExOut;
                var sysExUsed = 0;
                foreach (ref readonly var m in produced.Messages)
                {
                    if (outCount >= BridgeShm.MaxMidi) break;
                    if (m.IsSysEx)
                    {
                        var position = BridgeSysEx.TryWrite(sysExOut, ref sysExUsed, produced.GetSysEx(m));
                        if (position >= 0) outgoing[outCount++] = BridgeMidi.ForSysEx(m.Offset, position);
                        continue;
                    }
                    outgoing[outCount++] = new BridgeMidi { Offset = m.Offset, Status = m.Status, Data1 = m.Data1, Data2 = m.Data2 };
                }
            }
            shm.MidiOutCount = outCount;
            shm.Latency = latency?.LatencySamples ?? 0;
            shm.ResponseSeq = sequence;
            response.Set();
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _stop = true;
        _request?.Set();
        // 停止を確認できたときだけ、処理スレッドから参照される資源を解放する。
        if (_audioThread is { IsAlive: true } && !_audioThread.Join(2000)) return;
        _response?.Dispose();
        _request?.Dispose();
        _shm?.Dispose();
    }
}
