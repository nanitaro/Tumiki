// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Diagnostics;
using System.Text.Json.Nodes;
using Tumiki.Audio.Engine;
using Tumiki.Audio.Nodes;
using Tumiki.Bridge;
using Tumiki.Core.Graph;
using Tumiki.Core.Logging;
using Tumiki.Lv2;
using Tumiki.Plugins.Control;
using Tumiki.Plugins.Scanning;
using Tumiki.Plugins.Resources;

namespace Tumiki.Plugins;

/// <summary>
/// プラグインを別プロセス (Tumiki.PluginHost.exe) で動かすノード。32bit のプラグインは、64bit の本体の中では動かせないので、
/// x86 のブリッジで動かす。64bit のプラグインも、落ちても本体を巻き込まないよう、設定で別プロセスにできる。
/// <para>
/// ブリッジの中では、プロセス内の Vst3Node / Vst2Node がそのまま動く。本体側のこのノードは、
/// 音と MIDI を共有メモリで 1 ブロックずつ受け渡し (名前つきイベントで同期)、制御 (状態・プリセット・エディタ・設定) をパイプで頼む。
/// ブリッジが落ちても、本体は動き続ける (そのノードだけが無音になり、再起動できる)。
/// </para>
/// </summary>
public sealed class BridgedPluginNode : ILatencyNode, IStatefulNode, IPluginNode, IConnectionAwareNode, IEngineStopAwareNode, IPanicAwareNode, IRemoteEditorNode, IBridgedNode
{
    /// <summary>共有メモリで 1 ブロックに受け渡せる最大のサンプル数。それより長いブロックは分けて処理する。</summary>
    public const int Capacity = 8192;

    static readonly TimeSpan s_connectTimeout = TimeSpan.FromSeconds(20);
    static readonly TimeSpan s_initTimeout = TimeSpan.FromSeconds(120);
    static readonly TimeSpan s_callTimeout = TimeSpan.FromSeconds(30);
    static readonly TimeSpan s_statusTimeout = TimeSpan.FromSeconds(3);

    readonly string _format;
    readonly string _path;
    readonly string _classId;
    readonly bool _forcedBridge;
    readonly JsonObject _settings;
    readonly IReadOnlyList<PortInfo> _cachedPorts;
    readonly RemoteControl _control;
    int _sampleRate;

    readonly BridgeConnection _connection = new();
    NodeInfoDto? _info;
    string? _error;
    string? _lastState;
    int _latency;
    int _sequence;
    int _missed;
    volatile bool _dead;
    bool _editorOpen;
    StatusDto? _status;
    ConnectionsDto? _lastConnections;
    long _statusTicks;

    public BridgedPluginNode(string format, JsonObject settings)
    {
        _format = format;
        _settings = (JsonObject)settings.DeepClone();
        _path = settings["path"]?.GetValue<string>() ?? "";
        _classId = settings["classId"]?.GetValue<string>() ?? "";
        _forcedBridge = IsBridgeRequested(settings);
        Name = settings["name"]?.GetValue<string>() ?? Path.GetFileNameWithoutExtension(_path);
        _cachedPorts = PortCache.Read(settings) ?? DefaultPorts(settings);
        _sampleRate = NodeFactoryContext.SampleRate;
        _control = new RemoteControl(this);

        Launch();
        Ports = _info?.Ports ?? _cachedPorts;
    }

    internal static IReadOnlyList<PortInfo> DefaultPorts(JsonObject settings)
    {
        var instrument = settings["instrument"]?.GetValue<bool>() ?? false;
        var ports = new List<PortInfo> { PortInfo.MidiIn("midi", "MIDI") };
        // MIDI エフェクト (音の入出力がなく、MIDI を出すもの。PluginNodes.CreateSettings が書く)
        if (settings["midiOut"]?.GetValue<bool>() == true && NodeSettings.GetInt(settings, "audioIn", 2) == 0 && NodeSettings.GetInt(settings, "audioOut", 2) == 0)
        {
            ports.Add(PortInfo.MidiOut("midiout", "MIDI"));
            return ports;
        }
        if (!instrument) ports.AddRange(Enumerable.Range(1, 2).Select(i => PortInfo.AudioIn($"in{i}", $"{i}")));
        ports.AddRange(Enumerable.Range(1, 2).Select(i => PortInfo.AudioOut($"out{i}", $"{i}")));
        return ports;
    }

    /// <summary>このプラグインを、別プロセスで動かす必要があるか (32bit のプラグイン、または設定で別プロセスを選んだとき)。</summary>
    public static bool NeedsBridge(JsonObject settings)
    {
        if (IsBridgeRequested(settings)) return true;
        return BitnessMismatch(settings["path"]?.GetValue<string>() ?? "", settings["classId"]?.GetValue<string>() ?? "");
    }

    /// <summary>設定で「別プロセスで動かす」を選んでいるか。</summary>
    public static bool IsBridgeRequested(JsonObject settings) => settings["bridge"]?.GetValue<bool>() == true;

    /// <summary>プラグインのビット数が本体と違うか (違えば、本体の中では動かせない)。ファイルが見つからず分からないときは false。</summary>
    static bool BitnessMismatch(string path, string classId)
    {
        var bits = PluginBitness(path, classId);
        return bits != 0 && bits != (Environment.Is64BitProcess ? 64 : 32);
    }

    static int PluginBitness(string path, string classId)
    {
        if (path.Length == 0) return 0;
        // LV2 のパスはバンドルのフォルダなので、DLL は中の manifest.ttl で調べる
        var binary = PluginScanService.FormatOf(path) == "LV2" ? Lv2Bundle.FindBinary(path, classId)
            : path.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) ? path : PeInfo.ResolveVst3Binary(path);
        return binary == null ? 0 : PeInfo.GetBitness(binary);
    }

    // ---- 基本の情報 ----

    public string Name { get; }

    public string FilePath => _path;

    public string Format => _format;

    public IReadOnlyList<PortInfo> Ports { get; }

    public IPluginControl ControlSurface => _control;

    public bool IsLoaded => !_dead && _info is { Loaded: true };

    public bool IsInstrument => _info?.Instrument ?? (_settings["instrument"]?.GetValue<bool>() ?? false);

    public bool SupportsBypass => !IsInstrument;

    public string? Error => _error ?? _info?.Error;

    public string? StateWarning => _status?.StateWarning ?? _info?.StateWarning;

    public int LatencySamples => Volatile.Read(ref _latency);

    public event EventHandler? LatencyChanged;

    public event EventHandler? Reloaded;

    public string PresetFilter => _info?.PresetFilter ?? $"{Strings.Plugin_AllFilesFilter}|*.*";

    public string PresetExtension => _info?.PresetExtension ?? "";

    public string BridgeDescription
    {
        get
        {
            var bits = PluginBitness(_path, _classId);
            return bits == 32 ? Strings.Bridge_Description32 : Strings.Bridge_Description64;
        }
    }

    public bool RequiresBridge => BitnessMismatch(_path, _classId);

    public bool IsBridgeAlive => !_dead && _connection.IsAlive;

    public int MissedBlocks => Volatile.Read(ref _missed);

    // ---- 起動と終了 ----

    void Launch()
    {
        _error = null;
        _dead = false;
        try
        {
            var bits = PluginBitness(_path, _classId);
            if (bits == 0) throw new FileNotFoundException($"プラグインが見つかりません: {_path}");
            var host = PluginHostPaths.Executable(bits);
            if (!File.Exists(host)) throw new FileNotFoundException($"ブリッジの実行ファイルがありません: {host}");

            var channel = _connection.Start(host, s_connectTimeout, OnNotification, OnProcessExited);

            var settings = (JsonObject)_settings.DeepClone();
            if (_lastState != null) settings["state"] = _lastState;
            var node = channel.Call<InitRequest, NodeInfoDto>(BridgeOp.Init,
                new InitRequest(_format, settings.ToJsonString(), _sampleRate, _connection.SessionName, Capacity), s_initTimeout);
            _info = node;
            Volatile.Write(ref _latency, node.Latency);

            // ブリッジが共有メモリとイベントを作ったので、開く
            _connection.OpenAudioBuffers(node, Capacity);

            // 作り直したとき (再起動) は、前に知らされていた接続を、新しいブリッジにも知らせる (補助の入力を有効にするため)
            if (_lastConnections != null) channel.Call<ConnectionsDto, TextDto>(BridgeOp.ConnectionsChanged, _lastConnections, s_callTimeout);
        }
        catch (Exception ex)
        {
            _error = string.Format(Strings.Bridge_CannotStart, ex.Message);
            AppLog.Error("ブリッジ", _error, ex);
            _dead = true;
            StopProcess();
        }
    }

    void OnProcessExited(object? sender, EventArgs e)
    {
        if (_dead) return;
        _dead = true;
        var code = (sender as System.Diagnostics.Process) is { } p ? p.ExitCode : 0;
        _error = string.Format(Strings.Bridge_Exited, code);
        AppLog.Error("ブリッジ", _error);
    }

    void OnNotification(int kind, byte[] payload)
    {
        switch ((BridgeNotify)kind)
        {
            case BridgeNotify.LatencyChanged:
                Volatile.Write(ref _latency, BitConverter.ToInt32(payload));
                LatencyChanged?.Invoke(this, EventArgs.Empty);
                break;
            case BridgeNotify.EditorClosed:
                _editorOpen = false;
                EditorWindowClosed?.Invoke(this, EventArgs.Empty);
                break;
            case BridgeNotify.Reloaded:
                Reloaded?.Invoke(this, EventArgs.Empty);
                break;
            case BridgeNotify.EditorScaleChanged:
                EditorScaleChanged?.Invoke(System.Text.Encoding.UTF8.GetString(payload));
                break;
            case BridgeNotify.ProgramStripChanged:
                ProgramStripChanged?.Invoke(payload.Length > 0 && payload[0] == (byte)'1');
                break;
        }
    }

    void StopProcess()
    {
        _connection.Dispose();
        _editorOpen = false;
    }

    public void Restart()
    {
        AppLog.Info("ブリッジ", "ブリッジを立て直します");
        var state = TryCaptureState();
        if (state != null) _lastState = state;
        StopProcess();
        _info = null;
        _status = null;
        Launch();
        if (_dead == false) Reloaded?.Invoke(this, EventArgs.Empty);
    }

    public void Dispose() => StopProcess();

    // ---- エンジンから ----

    public void Prepare(EngineFormat format)
    {
        _sampleRate = format.SampleRate;
        if (_connection.Channel is not { IsClosed: false } channel || _dead) return;
        try { channel.Call(BridgeOp.Prepare, BridgeJson.Write(new PrepareRequest(format.SampleRate, format.MaxFrames)), s_callTimeout); }
        catch (Exception ex)
        {
            _error = string.Format(Strings.Bridge_PrepareFailed, ex.Message);
            AppLog.Error("ブリッジ", _error, ex);
        }
    }

    public void Process(ProcessContext context)
    {
        var shm = _connection.SharedMemory;
        var request = _connection.Request;
        var response = _connection.Response;
        if (shm == null || request == null || response == null || _dead) return;

        for (int offset = 0; offset < context.Frames; offset += shm.Capacity)
        {
            var frames = Math.Min(shm.Capacity, context.Frames - offset);
            if (!ProcessChunk(shm, request, response, context, offset, frames)) return;
        }
    }

    /// <summary>1 ブロック (の一部) を、ブリッジへ送って、結果を受け取る。ブリッジが時間内に答えなければ false (そのブロックは無音)。</summary>
    bool ProcessChunk(BridgeShm shm, EventWaitHandle request, EventWaitHandle response, ProcessContext context, int offset, int frames)
    {
        for (int i = 0; i < context.AudioInputs.Length && i < shm.InputChannels; i++)
            context.AudioInputs[i].AsSpan(offset, frames).CopyTo(shm.Input(i));

        var midiIn = shm.MidiIn;
        var midiCount = 0;
        // MIDI 入力のポートが複数あるプラグイン (S-MU2000 など) のために、全ポートのメッセージを、ポートの番号つきで入れる
        var sysExIn = shm.SysExIn;
        var sysExUsed = 0;
        for (int port = 0; port < context.MidiInputs.Length && port <= byte.MaxValue; port++)
        {
            var source = context.MidiInputs[port];
            foreach (ref readonly var m in source.Messages)
            {
                if (m.Offset < offset || m.Offset >= offset + frames || midiCount >= BridgeShm.MaxMidi) continue;
                if (m.IsSysEx)
                {
                    // SysEx は、本体を SysEx の領域に置いて、その位置を渡す (入りきらなければ捨てる)
                    var position = BridgeSysEx.TryWrite(sysExIn, ref sysExUsed, source.GetSysEx(m));
                    if (position >= 0) midiIn[midiCount++] = BridgeMidi.ForSysEx(m.Offset - offset, position, port);
                    continue;
                }
                midiIn[midiCount++] = new BridgeMidi { Offset = m.Offset - offset, Status = m.Status, Data1 = m.Data1, Data2 = m.Data2, Port = (byte)port };
            }
        }
        shm.MidiInCount = midiCount;
        shm.Frames = frames;
        var time = context.Transport.Advanced(offset, context.SampleRate);
        shm.WriteTransport(time.Tempo, time.PositionSamples, time.PositionPpq, time.IsPlaying, time.TimeSigNumerator, time.TimeSigDenominator);

        var sequence = ++_sequence;
        shm.RequestSeq = sequence;
        request.Set();

        // ブリッジの処理が終わるのを待つ。時間は、ブロックの長さの何倍か (最低 100 ms)。遅れて届いた前のブロックの応答は、通し番号で見分けて捨てる
        var budget = TimeSpan.FromMilliseconds(Math.Max(100, 8000.0 * frames / Math.Max(1, _sampleRate)));
        var watch = Stopwatch.StartNew();
        while (shm.ResponseSeq != sequence)
        {
            var remaining = budget - watch.Elapsed;
            if (remaining <= TimeSpan.Zero || !response.WaitOne(remaining))
            {
                if (shm.ResponseSeq == sequence) break;
                Interlocked.Increment(ref _missed);
                if (_connection.Process is { HasExited: true }) _dead = true;
                return false;
            }
        }

        for (int i = 0; i < context.AudioOutputs.Length && i < shm.OutputChannels; i++)
            shm.Output(i).Slice(0, frames).CopyTo(context.AudioOutputs[i].AsSpan(offset, frames));

        if (context.MidiOutputs.Length > 0)
        {
            var midiOut = shm.MidiOut;
            var count = Math.Min(shm.MidiOutCount, BridgeShm.MaxMidi);
            for (int i = 0; i < count; i++)
            {
                if (midiOut[i].Status == MidiMessage.SysExStatus)
                    context.MidiOutputs[0].AddSysEx(offset + midiOut[i].Offset, BridgeSysEx.Read(shm.SysExOut, midiOut[i].SysExPosition));
                else
                    context.MidiOutputs[0].Add(new MidiMessage(offset + midiOut[i].Offset, midiOut[i].Status, midiOut[i].Data1, midiOut[i].Data2));
            }
        }

        var latency = shm.Latency;
        if (latency != Volatile.Read(ref _latency))
        {
            Volatile.Write(ref _latency, latency);
            // 遅延補償のやり直しは、オーディオスレッドの外で
            Task.Run(() => LatencyChanged?.Invoke(this, EventArgs.Empty));
        }
        return true;
    }

    // ---- 制御 (パイプで頼む) ----

    bool CanCall => !_dead && _connection.Channel is { IsClosed: false } && _info != null;

    T? Call<T>(BridgeOp op, object? request, TimeSpan timeout) where T : class
    {
        if (!CanCall) return null;
        try { return _connection.Channel!.Call<object, T>(op, request ?? BridgeJson.Empty, timeout); }
        catch (Exception ex) when (ex is BridgeException or TimeoutException or IOException)
        {
            _error = ex.Message;
            return null;
        }
    }

    /// <summary>ノードの状態。画面が一定の間隔で何度も読むので、短い間は前の結果を使う。</summary>
    internal StatusDto? GetStatus()
    {
        var now = Stopwatch.GetTimestamp();
        if (_status != null && (now - _statusTicks) * 1000 / Stopwatch.Frequency < 150) return _status;
        var status = Call<StatusDto>(BridgeOp.GetStatus, null, s_statusTimeout);
        if (status != null)
        {
            _status = status;
            _statusTicks = now;
            _editorOpen = status.EditorOpen;
        }
        return _status;
    }

    internal void InvalidateStatus() => _statusTicks = 0;

    internal void SimpleCall(BridgeOp op, object request)
    {
        if (CanCall) _connection.Channel!.Call(op, BridgeJson.Write(request), s_callTimeout);
        InvalidateStatus();
    }

    internal LearnedDto? TakeLearned() => Call<LearnedDto>(BridgeOp.TakeLearned, null, s_statusTimeout);

    public bool TryApplySettings(JsonObject settings)
    {
        // プラグインや別プロセスの設定が変わったら、作り直す
        if (settings["path"]?.GetValue<string>() != _path || (settings["classId"]?.GetValue<string>() ?? "") != _classId) return false;
        if (IsBridgeRequested(settings) != _forcedBridge) return false;
        // ブリッジの中のノードは本体の中のノードと同じ型で、「別プロセスで動かす」を見ると作り直しを求めるので、外して渡す
        var forwarded = (JsonObject)settings.DeepClone();
        forwarded.Remove("bridge");
        var applied = Call<TextDto>(BridgeOp.TryApplySettings, new SettingsDto(forwarded.ToJsonString()), s_callTimeout);
        InvalidateStatus();
        return applied?.Text == "true";
    }

    public void OnConnectionsChanged(IReadOnlySet<string> connectedInputPorts, IReadOnlySet<string> connectedOutputPorts)
    {
        _lastConnections = new ConnectionsDto([.. connectedInputPorts], [.. connectedOutputPorts]);
        Call<TextDto>(BridgeOp.ConnectionsChanged, _lastConnections, s_callTimeout);
    }

    /// <summary>エンジンが止まった。ブリッジの中のノードに、鳴っていた声を消させる (ブリッジが落ちていれば何もしない)。</summary>
    public void OnEngineStopped()
    {
        Call<TextDto>(BridgeOp.EngineStopped, null, s_callTimeout);
        InvalidateStatus();
    }

    /// <summary>パニック。ブリッジの中のノードに、鳴っている声を消させる (ブリッジが落ちていれば何もしない)。</summary>
    public void Panic()
    {
        Call<TextDto>(BridgeOp.Panic, null, s_callTimeout);
        InvalidateStatus();
    }

    string? TryCaptureState()
    {
        var captured = Call<SettingsDto>(BridgeOp.CaptureState, null, s_callTimeout);
        return captured == null ? null : JsonNode.Parse(captured.Json)?["state"]?.GetValue<string>();
    }

    public void CaptureState(JsonObject settings)
    {
        settings["path"] = _path;
        settings["classId"] = _classId;
        settings["name"] = Name;
        settings["instrument"] = IsInstrument;
        PortCache.Write(settings, Ports);

        var captured = Call<SettingsDto>(BridgeOp.CaptureState, null, s_callTimeout);
        if (captured != null && JsonNode.Parse(captured.Json) is JsonObject fresh)
        {
            if (fresh["state"]?.GetValue<string>() is { } state)
            {
                settings["state"] = state;
                _lastState = state;
            }
        }
        else if (_lastState != null && settings["state"] == null)
        {
            // ブリッジが答えない (落ちた) ときは、最後に取り出せた状態を残す
            settings["state"] = _lastState;
        }
        if (_forcedBridge) settings["bridge"] = true;
    }

    public byte[]? SaveState()
    {
        var bytes = Call<BytesDto>(BridgeOp.SaveStateBytes, null, s_callTimeout);
        return bytes?.Base64 is { } text ? Convert.FromBase64String(text) : null;
    }

    public void SavePreset(string path) => ThrowIfFailed(Call<TextDto>(BridgeOp.SavePreset, new PathDto(path), s_callTimeout));

    public void LoadPreset(string path)
    {
        ThrowIfFailed(Call<TextDto>(BridgeOp.LoadPreset, new PathDto(path), s_callTimeout));
        InvalidateStatus();
    }

    void ThrowIfFailed(TextDto? result)
    {
        if (result == null) throw new InvalidOperationException(Error ?? "ブリッジが答えません");
    }

    public IReadOnlyList<ParameterValue> GetParameterValues() =>
        Call<List<ParameterValueDto>>(BridgeOp.GetParameterValues, null, s_callTimeout)?.Select(p => new ParameterValue(p.Key, p.Name, p.Value, p.Display, p.Steps)).ToList() ?? [];

    public void SetParameterValue(string key, double value) =>
        SimpleCall(BridgeOp.SetParameterValue, new SetParameterRequest(key, value));

    public IReadOnlyList<PluginParameterInfo> GetParameters() =>
        Call<List<ParameterDto>>(BridgeOp.GetParameters, null, s_callTimeout)?.Select(p => new PluginParameterInfo(p.Key, p.Name)).ToList() ?? [];

    // ---- エディタ (窓はブリッジが作る) ----

    /// <summary>VST3 の有無は、スキャンの結果の表で決まる。表は本体にしかないので (ブリッジの中では不明 = true)、ここで合わせて見る。</summary>
    public bool HasEditor => IsLoaded && _info is { HasEditor: true } && (_format != "VST3" || PluginNodes.EditorTable.Find(_path, _classId) != false);

    /// <summary>ブリッジの中のノードの答え。古いブリッジは知らせないので、そのときは形式の既定。</summary>
    public bool CanSendEditorScale => _info?.CanSendEditorScale ?? EditorScale.CanSendScale(Format);

    public IPluginEditor? CreateEditor() => null;

    public void ReleaseEditor(IPluginEditor editor) { }

    public event EventHandler? EditorWindowClosed;

    public bool IsEditorWindowOpen => _editorOpen;

    public event Action<string>? EditorScaleChanged;

    public event Action<bool>? ProgramStripChanged;

    public string? OpenEditorWindow(nint ownerWindow, string? scaleMode = null, bool? showPrograms = null)
    {
        if (!CanCall) return Error ?? Strings.Bridge_NotRunning;
        var result = Call<TextDto>(BridgeOp.OpenEditor, new OpenEditorRequest(ownerWindow, scaleMode, showPrograms), s_callTimeout);
        if (result == null) return Error ?? Strings.Bridge_NoAnswer;
        if (result.Text == null) _editorOpen = true;
        return result.Text;
    }

    public void CloseEditorWindow()
    {
        if (!CanCall || !_editorOpen) return;
        Call<TextDto>(BridgeOp.CloseEditor, null, s_callTimeout);
        _editorOpen = false;
    }

    // ---- IProgramTarget (画面から。ブリッジの状態の写しから答える) ----

    ChannelStatusDto? Channel(int channel) => GetStatus()?.Channels.FirstOrDefault(c => c.Channel == channel + 1);

    public bool HasProgramParameter(int channel) => Channel(channel)?.HasProgramParameter ?? false;

    public int ProgramCount(int channel) => Channel(channel)?.ProgramCount ?? 0;

    public string? ProgramName(int channel, int index) => Channel(channel) is { } c && c.CurrentProgram == index ? c.CurrentProgramName : null;

    public int CurrentProgram(int channel) => Channel(channel)?.CurrentProgram ?? -1;

    // エディタの窓はブリッジの中で、本物のノードを使って作る。こちらから選択欄を出すことはない
    public IReadOnlyList<string> GetProgramNames() => [];

    public void SelectProgram(int index) { }

    public string ProgramSource(int channel) => Channel(channel)?.Source ?? Strings.Bridge_SourceUnavailable;

    // ---- 画面への窓口 ----

    sealed class RemoteControl(BridgedPluginNode node) : IPluginControl
    {
        public ChannelProgramStatus[] Snapshot()
        {
            var status = node.GetStatus();
            if (status == null) return [];
            return status.Channels.Select(c => new ChannelProgramStatus(
                c.Channel, c.Msb, c.Lsb, c.Program, c.BankHandledByPlugin, (ProgramAction)c.LastAction, c.LastIndex, c.OutOfRange, c.Changes)).ToArray();
        }

        public bool IsBusy => node.GetStatus()?.Busy ?? false;

        public string? LastError => node.GetStatus()?.ControlError;

        public void BeginLearn(string parameterKey) => node.SimpleCall(BridgeOp.BeginLearn, new KeyDto(parameterKey));

        public void CancelLearn() => node.SimpleCall(BridgeOp.CancelLearn, new KeyDto(""));

        public bool TryTakeLearned(out int channel, out int controller)
        {
            var learned = node.TakeLearned();
            channel = learned?.Channel ?? -1;
            controller = learned?.Controller ?? -1;
            return learned is { Learned: true };
        }
    }
}
