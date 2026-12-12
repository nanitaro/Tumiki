// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Text.Json.Nodes;
using Tumiki.Audio.Devices;
using Tumiki.Audio.Engine;
using Tumiki.Audio.Nodes;
using Tumiki.Core.Devices;
using Tumiki.Core.Graph;
using Tumiki.Core.Project;
using Tumiki.Audio.Control;
using Tumiki.Audio.Diagnostics;

using Tumiki.Core.Logging;
using Tumiki.Audio.Resources;

namespace Tumiki.Audio.Session;

/// <summary>
/// グラフの編集とエンジンの開始・停止をまとめて扱う。すべて画面スレッドから呼ぶ。
/// グラフを変えるたびに実行プランを作り直してエンジンに渡し、デバイスの構成が変わったらエンジンを開き直す。
/// パッチ (グラフ全体の切り替え先) を複数持ち、MIDI のプログラムチェンジで切り替えられる。
/// </summary>
public sealed partial class GraphSession : IDisposable
{
    Dictionary<Guid, IAudioNode> _nodes = [];
    readonly SynchronizationContext? _context = SynchronizationContext.Current;
    DeviceSet? _devices;
    EngineFormat _format;
    PatchSwitchTap? _patchTap;

    public GraphModel Graph { get; private set; } = new();

    public AudioSettings Settings { get; private set; } = new();

    public AudioEngine Engine { get; } = new();

    public AudioDiagnostics Diagnostics { get; private set; } = new();

    public bool IsRunning => _devices != null;

    /// <summary>エンジンが使っているサンプルレートとブロックの長さ (動いているときだけ意味がある)。</summary>
    public EngineFormat Format => _format;

    public AudioDeviceRef? MasterDevice => _devices?.MasterRef;

    public string? MasterSampleFormat => _devices?.MasterSampleFormat;
    public RecordingMasterSettings RecordingMaster => _devices?.RecordingMaster ?? new(Settings.SampleRate,
        Settings.BitDepth == AudioBitDepth.Auto ? AudioBitDepth.Float32 : Settings.BitDepth, Settings.Dither,
        Settings.MuteDitherOnSilence);

    public AudioOutputCapabilities GetOutputCapabilities(AudioDeviceRef? device, IEnumerable<int> sampleRates) =>
        _devices?.GetOutputCapabilities(device, sampleRates) ?? AudioOutputCapabilities.Query(device, sampleRates);

    public string? LastError { get; private set; }

    public string? AudioWarning => _devices?.Warning;

    /// <summary>MIDI 入力が音になるまでの遅れのおおよそ (ミリ秒)。動いていないか、MIDI 入力がなければ null。</summary>
    public double? MidiInputLatencyMilliseconds => _devices?.MidiInputLatencyMilliseconds;

    /// <summary>低遅延の MIDI 入力が音になるまでの遅れの範囲 (ミリ秒)。動いていないか、低遅延の入力がないか、測り終わっていなければ null。</summary>
    public (double Min, double Max)? MidiInputLowLatencyRangeMilliseconds => _devices?.MidiInputLowLatencyRangeMilliseconds;

    public IReadOnlyList<DeviceStatus> DeviceStatuses => _devices?.Statuses ?? [];

    /// <summary>開いているデバイスの状態の説明 (エラーではないもの。例: プロセスループバックが対象を待っている)。</summary>
    public string? GetDeviceInfo(AudioDeviceRef device) => _devices?.GetInfo(device);

    public DeviceAudioFormat? GetDeviceAudioFormat(AudioDeviceRef? device, bool isOutput) => _devices?.GetAudioFormat(device, isOutput);

    public string? GetDeviceOutputDither(AudioDeviceRef? device) => _devices?.GetOutputDither(device);

    /// <summary>開いているマスターデバイスが、入力も開いているか (マスター入力の案内用)。エンジン停止中は null。</summary>
    public bool? MasterHasInput => _devices is { } devices ? devices.GetInputBus(devices.MasterRef) != null : null;

    /// <summary>グラフかエンジンの状態が変わった。</summary>
    public event EventHandler? Changed;

    public IAudioNode? GetNode(Guid id) => _nodes.GetValueOrDefault(id);

    // ---- グラフの編集 ----

    public NodeModel AddNode(string typeId, double x, double y, JsonObject? settings = null, string? name = null)
    {
        var type = NodeRegistry.Find(typeId) ?? throw new ArgumentException($"未知のノードの種類です: {typeId}");
        // 新規作成時だけ追従を既定にする。読み込み済みの設定や旧プロジェクトの既定値は変えない。
        if (settings is null && typeId == FileRecorderNode.TypeId)
            settings = new JsonObject { ["followMasterBitDepth"] = true, ["followMasterDither"] = true };
        // マスター出力のノードは 1 つだけ。すでにあれば、新しいノードは、マスターと同じデバイスを個別に指す
        if (settings is null && typeId == AudioOutputNode.TypeId && HasMasterOutput && ResolveMasterDevice() is { } master)
        {
            settings = [];
            NodeSettings.Set(settings, "device", master);
        }
        var model = new NodeModel(Guid.NewGuid(), typeId, name ?? type.DisplayName, settings) { X = x, Y = y };
        AddNodeTo(Graph, _nodes, model, type);
        OnGraphChanged(devicesMayChange: true);
        return model;
    }

    /// <summary>
    /// 足す前に、そのノードの種類が持つポートを知る (ポートからドラッグして足すとき、つなげる種類かを見分けるため)。
    /// 既定の設定で一時的に作るだけで、グラフにもエンジンにも入れない。作れなければ空。
    /// </summary>
    public IReadOnlyList<PortInfo> PreviewPorts(NodeTypeInfo type)
    {
        try
        {
            var settings = new JsonObject();
            if (type.PendingPorts != null) return type.PendingPorts(settings);
            var node = type.Create(settings);
            var ports = node.Ports;
            (node as IDisposable)?.Dispose();
            return ports;
        }
        catch (Exception)
        {
            return [];
        }
    }

    // ---- マスター出力 (出力ノードで device が未設定のもの。グラフに 1 つまで) ----

    /// <summary>オーディオ設定のマスターデバイス (未設定なら、既定の出力デバイス)。</summary>
    public AudioDeviceRef? ResolveMasterDevice() => Settings.MasterDevice ?? AudioDeviceCatalog.DefaultOutput();

    static bool IsMasterOutput(string typeId, JsonObject settings) =>
        typeId == AudioOutputNode.TypeId && NodeSettings.GetAudioDevice(settings) == null;

    public static bool IsMasterOutput(NodeModel node) => IsMasterOutput(node.TypeId, node.Settings);

    public bool HasMasterOutput => Graph.Nodes.Any(n => IsMasterOutput(n.TypeId, n.Settings));

    /// <summary>
    /// ノードの並びの中のマスター出力を 1 つに絞る。2 つ目以降は、マスターと同じデバイスを個別に指す形にする。
    /// includeExisting が true なら、いまのグラフにあるマスター出力も数える (貼り付け用)。マスターを解決できなければ何もしない。
    /// </summary>
    public void LimitMasterOutputs(IEnumerable<NodeDocument> documents, bool includeExisting)
    {
        if (ResolveMasterDevice() is not { } master) return;
        var taken = includeExisting && HasMasterOutput;
        foreach (var n in documents)
        {
            if (!IsMasterOutput(n.TypeId, n.Settings)) continue;
            if (taken) NodeSettings.Set(n.Settings, "device", master);
            else taken = true;
        }
    }

    static bool AppliesTempo(string typeId, JsonObject settings) =>
        typeId == MidiFilePlayerNode.TypeId && settings["applyTempo"] is JsonValue v && v.TryGetValue<bool>(out var on) && on;

    /// <summary>
    /// 画面のテンポをファイルに合わせる MIDI ファイル再生ノードは、グラフに 1 つまで。ノードの並びの中の 2 つ目以降は、反映をやめる設定にする。
    /// includeExisting が true なら、いまのグラフにあるものも数える (貼り付け・複製用。貼ったほうを外す)。
    /// </summary>
    public void LimitTempoSources(IEnumerable<NodeDocument> documents, bool includeExisting)
    {
        var taken = includeExisting && Graph.Nodes.Any(n => AppliesTempo(n.TypeId, n.Settings));
        foreach (var n in documents)
        {
            if (!AppliesTempo(n.TypeId, n.Settings)) continue;
            if (taken) n.Settings["applyTempo"] = false;
            else taken = true;
        }
    }

    /// <summary>
    /// この MIDI ファイル再生ノードを、画面のテンポを合わせる相手にする (後から設定したノードが優先)。ほかのノードの設定は、反映をやめる形にする。
    /// 1 回の操作として履歴に積む。設定が変わった、ほかのノードの ID を返す。
    /// </summary>
    public IReadOnlyList<Guid> SetMidiTempoSource(Guid id)
    {
        var target = Graph.FindNode(id) ?? throw new ArgumentException($"ノードがありません: {id}");
        if (target.TypeId != MidiFilePlayerNode.TypeId) throw new ArgumentException($"MIDI ファイル再生ではありません: {id}");
        var commands = new List<IEditCommand>();
        var changed = new List<Guid>();
        foreach (var other in Graph.Nodes.Where(n => n.Id != id && AppliesTempo(n.TypeId, n.Settings)).ToList())
        {
            var after = (JsonObject)other.Settings.DeepClone();
            after["applyTempo"] = false;
            commands.Add(new NodeSettingsCommand(other.Id, other.Settings, after));
            changed.Add(other.Id);
        }
        var mine = (JsonObject)target.Settings.DeepClone();
        mine["applyTempo"] = true;
        commands.Add(new NodeSettingsCommand(id, target.Settings, mine));
        History.Execute(new CompositeCommand(Strings.History_TempoFromFile, commands), this);
        return changed;
    }

    // 画面のテンポを合わせる相手 (オーディオスレッドが読むので、グラフが変わるたびに引き直して持つ。辞書を回さないため)
    MidiFilePlayerNode? _tempoSource;

    void RefreshTempoSource() =>
        _tempoSource = _nodes.Values.OfType<MidiFilePlayerNode>().FirstOrDefault(n => n.ApplyTempo);

    /// <summary>画面のテンポを、MIDI ファイルのテンポに合わせているか (ファイルにテンポがあり、外部クロックが届いていないとき)。</summary>
    public bool IsTempoFromFile => _tempoSource is { HasTempoMap: true } && !IsFollowingClock;

    /// <summary>
    /// このノードをマスター出力にする。ほかのマスター出力は、マスターと同じデバイスを個別に指す形にする。
    /// 1 回の操作として履歴に積む。設定が変わった、ほかのノードの ID を返す。
    /// </summary>
    public IReadOnlyList<Guid> SetMasterOutput(Guid id)
    {
        var target = Graph.FindNode(id) ?? throw new ArgumentException($"ノードがありません: {id}");
        if (IsMasterOutput(target.TypeId, target.Settings)) return [];
        var commands = new List<IEditCommand>();
        var changed = new List<Guid>();
        if (ResolveMasterDevice() is { } master)
        {
            foreach (var other in Graph.Nodes.Where(n => n.Id != id && IsMasterOutput(n.TypeId, n.Settings)).ToList())
            {
                var after = (JsonObject)other.Settings.DeepClone();
                NodeSettings.Set(after, "device", master);
                commands.Add(new NodeSettingsCommand(other.Id, other.Settings, after));
                changed.Add(other.Id);
            }
        }
        var mine = (JsonObject)target.Settings.DeepClone();
        NodeSettings.Set<AudioDeviceRef>(mine, "device", null);
        commands.Add(new NodeSettingsCommand(id, target.Settings, mine));
        History.Execute(new CompositeCommand(Strings.History_MasterOutput, commands), this);
        return changed;
    }

    /// <summary>書き出しておいたノードを、同じ ID のまま戻す (元に戻す操作で、消したノードを戻すため)。</summary>
    public NodeModel AddNode(NodeDocument document)
    {
        var type = NodeRegistry.Find(document.TypeId) ?? throw new ArgumentException($"未知のノードの種類です: {document.TypeId}");
        if (Graph.FindNode(document.Id) != null) throw new InvalidOperationException($"同じ ID のノードがあります: {document.Id}");
        var model = document.ToModel();
        AddNodeTo(Graph, _nodes, model, type);
        OnGraphChanged(devicesMayChange: true);
        return model;
    }

    /// <summary>ノード 1 つを、中の状態 (プラグインの状態など) も含めて書き出す。</summary>
    public NodeDocument CaptureNode(Guid id)
    {
        var model = Graph.FindNode(id) ?? throw new ArgumentException($"ノードがありません: {id}");
        if (_nodes.GetValueOrDefault(id) is IStatefulNode stateful) stateful.CaptureState(model.Settings);
        return NodeDocument.From(model);
    }

    /// <summary>編集の履歴 (元に戻す・やり直す)。グラフを丸ごと替える操作 (開く、新規、パッチの切り替え) で消す。</summary>
    public EditHistory History { get; } = new();

    /// <summary>ノードを作って、指定のグラフに加える。エンジンが動いていれば、すぐ処理できるよう準備する。</summary>
    void AddNodeTo(GraphModel graph, Dictionary<Guid, IAudioNode> nodes, NodeModel model, NodeTypeInfo type)
    {
        NodeFactoryContext.SampleRate = IsRunning ? _format.SampleRate : Settings.SampleRate;
        var deferred = AsyncLoading && _context != null && type.PendingPorts != null;
        var node = deferred ? new PendingNode(type.PendingPorts!(model.Settings)) : type.Create(model.Settings);
        graph.AddNode(model);
        SetNodePorts(graph, model, node);
        nodes[model.Id] = node;
        WatchLatency(model.Id, node);
        if (IsRunning)
        {
            node.Prepare(_format);
            (node as IDeviceNode)?.AttachDevices(_devices);
        }
        if (deferred)
            _nodeLoader.Start(_context!, type, (JsonObject)model.Settings.DeepClone(), NodeFactoryContext.SampleRate,
                (loaded, error) => CompleteLoading(model.Id, (PendingNode)node, loaded, error));
    }

    /// <summary>ノードを消す。一緒に外れた接続を返す。</summary>
    public IReadOnlyList<ConnectionModel> RemoveNode(Guid id)
    {
        var removed = Graph.RemoveNode(id);
        if (_nodes.Remove(id, out var node))
        {
            // プランを差し替えてから、オーディオスレッドが使い終わるのを待って破棄する
            OnGraphChanged(devicesMayChange: node is IDeviceNode);
            Engine.Retire(node);
        }
        return removed;
    }

    public ConnectionCheck Connect(ConnectionModel connection)
    {
        var check = Graph.CanConnect(connection);
        if (check != ConnectionCheck.Ok) return check;
        Graph.Connect(connection);
        OnGraphChanged(devicesMayChange: false);
        return check;
    }

    public void Disconnect(ConnectionModel connection)
    {
        if (Graph.Disconnect(connection)) OnGraphChanged(devicesMayChange: false);
    }

    /// <summary>ノードの設定を変える。ポートが変わって外れた接続を返す。</summary>
    public IReadOnlyList<ConnectionModel> UpdateNodeSettings(Guid id, JsonObject settings, bool forceReload = false)
    {
        var model = Graph.FindNode(id) ?? throw new ArgumentException($"ノードがありません: {id}");
        var previousSettings = model.Settings;
        model.Settings = (JsonObject)settings.DeepClone();
        var old = _nodes[id];
        // 音源の読み込み中にファイルを変えた場合も、古い読み込みとは別の仮ノードにする。
        var soundFont = model.TypeId == SoundFontNode.TypeId;
        var restartPending = soundFont && old is PendingNode && !SoundFontNode.SameSourceSettings(previousSettings, model.Settings);
        if (!forceReload && !restartPending && old.TryApplySettings(model.Settings))
        {
            RefreshTempoSource();
            Changed?.Invoke(this, EventArgs.Empty);
            return [];
        }

        NodeFactoryContext.SampleRate = IsRunning ? _format.SampleRate : Settings.SampleRate;
        var type = NodeRegistry.Find(model.TypeId)!;
        var deferred = soundFont && AsyncLoading && _context != null;
        IAudioNode node = deferred ? new PendingNode(type.PendingPorts!(model.Settings)) : type.Create(model.Settings);
        var removed = SetNodePorts(Graph, model, node);
        _nodes[id] = node;
        WatchLatency(id, node);
        if (IsRunning)
        {
            node.Prepare(_format);
            (node as IDeviceNode)?.AttachDevices(_devices);
        }
        OnGraphChanged(devicesMayChange: node is IDeviceNode);
        Engine.Retire(old);
        if (deferred)
            _nodeLoader.Start(_context!, type, (JsonObject)model.Settings.DeepClone(), NodeFactoryContext.SampleRate,
                (loaded, error) => CompleteLoading(model.Id, (PendingNode)node, loaded, error));
        return removed;
    }

    /// <summary>遅延が変わったら、実行プランを作り直して遅延補償をやり直す。通知は別のスレッドから来ることがあるので、画面スレッドへ移す。</summary>
    void WatchLatency(Guid id, IAudioNode node)
    {
        if (node is not ILatencyNode latency) return;
        latency.LatencyChanged += (_, _) =>
        {
            void Rebuild()
            {
                // その間にノードが消えたり作り直されたりしていたら何もしない
                if (_nodes.TryGetValue(id, out var current) && ReferenceEquals(current, node)) OnGraphChanged(devicesMayChange: false);
            }
            if (_context != null) _context.Post(_ => Rebuild(), null);
            else Rebuild();
        };
    }

    /// <summary>ノードを通常 / バイパス / ミュートにする。実行プランは作り直さない (次のブロックから効く)。</summary>
    public void SetNodeMode(Guid id, NodeMode mode)
    {
        var model = Graph.FindNode(id);
        if (model == null || model.Mode == mode) return;
        if (mode == NodeMode.Bypass && !model.CanBypass) return;
        var wasNormal = model.Mode == NodeMode.Normal;
        model.Mode = mode;
        // MIDI 出力はフェードしない。送信予定を取り消して、外部で鳴っている音をすぐ止める。
        if (wasNormal && _nodes.GetValueOrDefault(id) is MidiOutputNode midiOutput) midiOutput.Silence();
        // 止めている間はノートオフが届かないので、鳴っている声を消す (戻したときに鳴り続けないように)。
        // 先に消すと、フェードで小さくしていく途中の音がいきなり切れるので、フェードが終わってから消す
        if (wasNormal && _nodes.GetValueOrDefault(id) is IPanicAwareNode aware)
        {
            void Silence()
            {
                // その間に通常へ戻されたり、ノードが作り直されたりしていたら何もしない
                if (model.Mode == NodeMode.Normal || !ReferenceEquals(_nodes.GetValueOrDefault(id), aware)) return;
                try { aware.Panic(); }
                catch (Exception ex) { LastError = $"{model.Name}: {ex.Message}"; }
            }
            if (_context == null) Silence();
            else _ = Task.Delay(ModeSilenceDelay).ContinueWith(_ => _context.Post(_ => Silence(), null), TaskScheduler.Default);
        }
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>バイパス / ミュートにしてから、そのノードの声を消すまでの待ち (フェードの長さ + ブロックの先読みの分の余裕)。</summary>
    public static TimeSpan ModeSilenceDelay { get; } = TimeSpan.FromMilliseconds(RenderPlan.FadeSeconds * 1000 + 100);

    static IReadOnlyList<ConnectionModel> SetNodePorts(GraphModel graph, NodeModel model, IAudioNode node)
    {
        var removed = graph.SetPorts(model.Id, node.Ports, node is not PendingNode && node.SupportsBypass);
        // 仮の端子では保存状態を変更しない。確定後に、発音を再開させずミュートへ移す。
        if (node is not PendingNode && model.Mode == NodeMode.Bypass && !model.CanBypass) model.Mode = NodeMode.Mute;
        return removed;
    }

    /// <summary>パニック: すべてのノード (音源のプラグインなど) と MIDI 出力に、鳴っている音を止めさせる。エンジンは止めない。</summary>
    public void Panic()
    {
        foreach (var (id, node) in _nodes)
        {
            if (node is not IPanicAwareNode aware) continue;
            try { aware.Panic(); }
            catch (Exception ex) { LastError = $"{Graph.FindNode(id)?.Name}: {ex.Message}"; }
        }
        _devices?.RequestMidiPanic();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// ノードの名前を変える。前後の空白は取り、空の名前は断る (false)。名前が同じなら何もしない (true)。
    /// 名前は、保存ファイルと、外部操作 (OSC のアドレス) でノードを指すのに使う。
    /// </summary>
    public bool RenameNode(Guid id, string name)
    {
        var model = Graph.FindNode(id) ?? throw new ArgumentException($"ノードがありません: {id}");
        name = name.Trim();
        if (name.Length == 0) return false;
        if (model.Name == name) return true;
        model.Name = name;
        Changed?.Invoke(this, EventArgs.Empty);
        return true;
    }

    public void SetNodePosition(Guid id, double x, double y)
    {
        var model = Graph.FindNode(id);
        if (model == null) return;
        model.X = x;
        model.Y = y;
    }

    // ---- エンジン ----

    /// <summary>オーディオ設定を変える。動いていれば開き直す。</summary>
    public void ApplySettings(AudioSettings settings)
    {
        Settings = settings;
        if (IsRunning) Restart();
        else Changed?.Invoke(this, EventArgs.Empty);
    }

    public bool Start()
    {
        if (IsRunning) return true;
        LastError = null;
        Diagnostics = new();
        try
        {
            var master = ResolveMasterDevice()
                ?? throw new InvalidOperationException(Strings.Session_NoOutputDevice);
            var requirements = CollectRequirements();
            var devices = DeviceSet.Open(Settings, master, requirements, Engine);
            _openedSignature = Signature(requirements);
            _format = new EngineFormat(devices.SampleRate, devices.BlockSize);
            foreach (var node in _nodes.Values)
            {
                (node as IMasterAudioAwareNode)?.SetMasterAudio(devices.RecordingMaster);
                node.Prepare(_format);
                (node as IDeviceNode)?.AttachDevices(devices);
            }
            NotifyConnections();
            _devices = devices;
            devices.ConfigureDiagnostics(Diagnostics);
            ConfigureNodeDiagnostics();
            Engine.Diagnostics = Diagnostics.Register(Engine, Strings.Diag_Engine, _format.SampleRate);
            Engine.SetHook(devices);
            Engine.SetPlan(RenderPlan.Build(Graph, _nodes, _format));
            Engine.SetTaps(CreateTaps(devices));
            Engine.IsRunning = true;
            Diagnostics.Start();
            devices.Start();
            AppLog.Info("エンジン", $"開始しました: {_format.SampleRate} Hz、ブロック {_format.MaxFrames}、ノード {_nodes.Count} 個" + (devices.Warning is { } warning ? $"。警告: {warning}" : ""));
            return true;
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
            AppLog.Error("エンジン", "開始できませんでした", ex);
            StopCore();
            return false;
        }
        finally
        {
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    public void Stop()
    {
        StopCore();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    void StopCore()
    {
        if (_devices != null && AppLog.Enabled) AppLog.Info("エンジン", "停止します" + (Diagnostics.Snapshot().Summary is { Length: > 0 } summary ? $"。診断: {summary}" : ""));
        Diagnostics.Stop();
        // デバイスを先に止めてコールバックが来ないようにしてから、ノードとの関係を切る
        _devices?.Dispose();
        _devices = null;
        Engine.IsRunning = false;
        Engine.Diagnostics = null;
        Engine.SetHook(null);
        Engine.SetTaps([]);
        _patchTap = null;
        _clockFollower = null;
        _externalControl?.ReleaseTaps();
        Engine.SetPlan(null);
        foreach (var node in _nodes.Values) (node as IDeviceNode)?.AttachDevices(null);
        Engine.CollectRetired();
        // 止めたあとのノートオフは届かないので、音源が鳴っていた声を消しておく (再開したときに鳴り続けないように)
        foreach (var node in _nodes.Values)
        {
            if (node is not IEngineStopAwareNode aware) continue;
            try { aware.OnEngineStopped(); }
            catch { }
        }
    }

    void Restart()
    {
        StopCore();
        Start();
    }

    /// <summary>グラフの処理の前後で動く仕組み (パッチの切り替えの監視、MIDI クロックの追従と送出) を作る。</summary>
    IEngineTap[] CreateTaps(DeviceSet devices)
    {
        var taps = new List<IEngineTap>();
        // 追従は、トランスポートを決める前に入力を見るので、先に置く (送出は、追従したテンポで送れる)
        if (Sync.ClockInput is { } clockInput && devices.GetMidiInput(clockInput) is { } clockBuffer)
        {
            _clockFollower = new MidiClockFollower(clockBuffer, Sync.FollowStartStop, _format.SampleRate);
            taps.Add(_clockFollower);
        }
        // ファイルのテンポの反映は、追従のあとに置く (外部のクロックが届いているあいだは、何もしない。送出は、反映したテンポで送れる)
        taps.Add(new MidiFileTempoTap(() => _tempoSource, () => IsFollowingClock));
        taps.AddRange(ExternalControl.CreateTaps(devices)); // 外部操作の MIDI (割り当てのあるデバイス)
        var clockTargets = Sync.ClockOutputs.Select(devices.GetMidiOutput).OfType<MidiBuffer>().ToArray();
        if (clockTargets.Length > 0) taps.Add(new MidiClockSender(clockTargets, Sync.SendSongPosition, Sync.ClockWhileStopped, _format.SampleRate));
        if (PatchSwitch is { Enabled: true, Device: { } switchDevice } && devices.GetMidiInput(switchDevice) is { } switchBuffer)
        {
            _patchTap = new PatchSwitchTap(switchBuffer, PatchSwitch.Channel);
            taps.Add(_patchTap);
        }
        return [.. taps];
    }

    MidiClockFollower? _clockFollower;

    /// <summary>MIDI クロックの同期の設定。</summary>
    public SyncSettings Sync { get; private set; } = new();

    /// <summary>MIDI クロックの同期の設定を変える。動いていれば、デバイスを開き直す。</summary>
    public void SetSync(SyncSettings settings)
    {
        Sync = settings;
        if (IsRunning) Restart();
        else Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>外部の MIDI クロックに追従する設定で、いまクロックが届いているか。</summary>
    public bool IsFollowingClock => _clockFollower?.IsReceiving ?? false;

    /// <summary>外部の MIDI クロックに追従する設定か (テンポや再生を画面から変えても、クロックで上書きされる)。</summary>
    public bool IsClockFollowEnabled => Sync.ClockInput != null;

    internal DeviceRequirements CollectRequirements()
    {
        var req = new DeviceRequirements();
        foreach (var node in _nodes.Values) (node as IDeviceNode)?.CollectRequirements(req);
        // マスター入力のノードがあれば、マスターの ASIO ドライバを入力付き (全二重) で開かせる
        if (_nodes.Values.Any(n => n is AudioInputNode { UsesMasterInput: true }) && ResolveMasterDevice() is { Api: AudioApi.Asio } master)
            req.AudioInputs.Add(master);
        if (PatchSwitch is { Enabled: true, Device: { } device }) req.MidiInputs.Add(device);
        foreach (var output in Sync.ClockOutputs) req.MidiOutputs.Add(output);
        if (Sync.ClockInput is { } clockInput) req.MidiInputs.Add(clockInput);
        foreach (var controlDevice in ExternalControl.DevicesOf(Control)) req.MidiInputs.Add(controlDevice);
        return req;
    }

    static string Signature(DeviceRequirements r) => string.Join("|",
        r.AudioOutputs.Select(d => $"o:{d.Api}:{d.Id}").Concat(r.AudioInputs.Select(d => $"i:{d.Api}:{d.Id}"))
            .Concat(r.MidiInputs.Select(d => $"mi:{d.Api}:{d.Id}")).Concat(r.MidiOutputs.Select(d => $"mo:{d.Api}:{d.Id}"))
            .Order());

    string? _openedSignature;

    void OnGraphChanged(bool devicesMayChange)
    {
        RefreshTempoSource();
        foreach (var node in _nodes.Values) (node as IMasterAudioAwareNode)?.SetMasterAudio(RecordingMaster);
        NotifyConnections();
        if (IsRunning)
        {
            if (devicesMayChange)
            {
                var requirements = CollectRequirements();
                if (Signature(requirements) != _openedSignature)
                {
                    Restart();
                    return;
                }
                // MIDI 入力の低遅延 / 安定は、開き直さずに切り替える (音を途切れさせない)
                _devices?.ApplyMidiInputTiming(requirements.LowLatencyMidiInputs);
            }
            ConfigureNodeDiagnostics();
            Engine.SetPlan(RenderPlan.Build(Graph, _nodes, _format));
        }
        Changed?.Invoke(this, EventArgs.Empty);
    }

    void ConfigureNodeDiagnostics()
    {
        foreach (var (id, node) in _nodes)
            (node as IAudioDiagnosticsAwareNode)?.SetAudioDiagnostics(Diagnostics, $"{Graph.FindNode(id)?.Name} [{id.ToString()[..8]}]");
    }

    /// <summary>接続の状況を、知りたいノードへ伝える (プラグインの補助入力・補助出力を、つながっているときだけ有効にするため)。</summary>
    void NotifyConnections()
    {
        foreach (var (id, node) in _nodes)
        {
            if (node is not IConnectionAwareNode aware) continue;
            var inputs = Graph.Connections.Where(c => c.TargetNodeId == id).Select(c => c.TargetPortId).ToHashSet();
            var outputs = Graph.Connections.Where(c => c.SourceNodeId == id).Select(c => c.SourcePortId).ToHashSet();
            try
            {
                aware.OnConnectionsChanged(inputs, outputs);
            }
            catch (Exception ex)
            {
                // ノードの側の失敗 (プラグインがバスの切り替えを受け付けない、など) で、グラフの編集を止めない
                LastError = $"{Graph.FindNode(id)?.Name}: {ex.Message}";
            }
        }
    }

    /// <summary>画面スレッドのタイマーから定期的に呼ぶ。</summary>
    public void Tick()
    {
        Engine.CollectRetired();
        Engine.ReclaimMemoryIfRequested();
    }

    public void Dispose()
    {
        StopCore();
        _externalControl?.Dispose();
        foreach (var node in _nodes.Values) node.Dispose();
        _nodes.Clear();
    }
}
