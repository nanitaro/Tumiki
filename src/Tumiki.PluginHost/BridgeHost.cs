// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.IO.Pipes;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Threading;
using Tumiki.Audio.Engine;
using Tumiki.Audio.Nodes;
using Tumiki.Bridge;
using Tumiki.Core.Graph;
using Tumiki.Plugins;

namespace Tumiki.PluginHost;

/// <summary>
/// ブリッジ (--bridge): プラグイン 1 つを、本体とは別のプロセスで動かす。本体と同じノード (Vst3Node / Vst2Node) をここで動かし、
/// 本体とは、制御をパイプ、音と MIDI を共有メモリ + 名前つきイベントでやり取りする。エディタの窓も、ここで作る。
/// 画面の仕事 (ノードの作成、状態、エディタ) は、この STA のスレッドで行い、音の処理は専用のスレッドで行う。
/// </summary>
internal sealed partial class BridgeHost
{
    readonly string _session;
    readonly Application _app;
    readonly Dispatcher _dispatcher;
    BridgeChannel? _channel;
    IAudioNode? _node;
    IPluginNode? _plugin;
    BridgeAudioWorker? _audio;
    readonly BridgeEditorController _editor;

    BridgeHost(string session)
    {
        _session = session;
        _editor = new BridgeEditorController((kind, payload) => _channel?.Notify(kind, payload));
        _app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        _dispatcher = _app.Dispatcher;
    }

    /// <summary>ブリッジを動かす。STA のスレッドで、本体との接続が切れるか、終了を頼まれるまで戻らない。</summary>
    public static int Run(string session)
    {
        var result = 0;
        var thread = new Thread(() => result = new BridgeHost(session).RunCore()) { Name = "ブリッジの画面" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        return result;
    }

    int RunCore()
    {
        // 自分と同じユーザーが作ったパイプにだけ繋ぐ (本体側も自分のユーザーだけに限っている。偽の相手に繋がないため)
        var pipe = new NamedPipeClientStream(".", BridgeNames.Pipe(_session), PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        try
        {
            pipe.Connect(20000);
        }
        catch (TimeoutException)
        {
            return 2;
        }

        _channel = new BridgeChannel(pipe) { RequestHandler = (op, payload) => _dispatcher.Invoke(() => Handle((BridgeOp)op, payload)) };
        // 本体が終了したら (パイプが切れたら)、ブリッジも終了する
        _channel.Closed += () => _dispatcher.BeginInvoke(() => _app.Shutdown());
        _channel.Start();

        _app.Run();

        _audio?.Dispose();
        _editor.Close();
        try { _node?.Dispose(); } catch { }
        _channel.Dispose();
        return 0;
    }

    // ---- 要求の処理 (STA のスレッドで) ----

    NodeInfoDto Init(InitRequest request)
    {
        if (_node != null) throw new InvalidOperationException("すでに初期化されています");
        NodeFactoryContext.SampleRate = request.SampleRate;
        var settings = JsonNode.Parse(request.SettingsJson)!.AsObject();

        // プロセス内のノードを、ここで作る (ここは別プロセスなので、ここでさらに別プロセスにはしない)
        _node = PluginNodes.CreateInProcess(request.Format, settings);
        _plugin = (IPluginNode)_node;

        if (_node is ILatencyNode latency)
            latency.LatencyChanged += (_, _) => _channel?.Notify(BridgeNotify.LatencyChanged, BitConverter.GetBytes(latency.LatencySamples));
        _plugin.Reloaded += (_, _) => _channel?.Notify(BridgeNotify.Reloaded);

        var ports = _node.Ports;
        int Count(PortKind kind, PortDirection direction) => ports.Count(p => p.Kind == kind && p.Direction == direction);
        var audioIn = Count(PortKind.Audio, PortDirection.Input);
        var audioOut = Count(PortKind.Audio, PortDirection.Output);
        var midiOut = Count(PortKind.Midi, PortDirection.Output);

        _audio = new BridgeAudioWorker(_session, _node, request.Capacity, request.SampleRate);

        return new NodeInfoDto(
            _plugin.Name, _plugin.IsInstrument, _plugin.IsLoaded, _plugin.Error, _plugin.StateWarning, _plugin.LatencySamples,
            [.. ports], audioIn, audioOut, midiOut > 0, _plugin.PresetFilter, _plugin.PresetExtension, _plugin.HasEditor, _plugin.CanSendEditorScale);
    }

    StatusDto Status()
    {
        var plugin = _plugin!;
        var control = plugin.ControlSurface;
        var snapshot = control.Snapshot();
        var channels = new List<ChannelStatusDto>(16);
        for (int c = 0; c < 16; c++)
        {
            var s = snapshot.FirstOrDefault(x => x.Channel == c + 1);
            var current = plugin.CurrentProgram(c);
            channels.Add(new ChannelStatusDto(
                c + 1, s.Msb, s.Lsb, s.Program, s.BankHandledByPlugin, (int)s.LastAction, s.LastIndex, s.OutOfRange, s.Changes,
                current, current >= 0 ? plugin.ProgramName(c, current) : null, plugin.ProgramSource(c), plugin.HasProgramParameter(c), plugin.ProgramCount(c)));
        }
        return new StatusDto(plugin.IsLoaded, plugin.Error, plugin.StateWarning, plugin.LatencySamples, control.IsBusy, control.LastError, _editor.IsOpen, channels);
    }
}
