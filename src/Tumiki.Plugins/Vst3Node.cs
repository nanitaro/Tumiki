// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Text.Json.Nodes;
using NAudio.Vst3;
using Tumiki.Audio.Engine;
using Tumiki.Audio.Nodes;
using Tumiki.Core.Graph;
using Tumiki.Core.Logging;
using Tumiki.Plugins.Control;
using Tumiki.Plugins.Scanning;
using MidiMessage = Tumiki.Audio.Engine.MidiMessage;
using Tumiki.Plugins.Resources;

namespace Tumiki.Plugins;

/// <summary>
/// VST3 プラグイン 1 つ分のノード (プロセス内で動かす 64bit 用)。拡張した NAudio.Vst3 (external/NAudio) を使う。
/// <list type="bullet">
/// <item>どのプラグインも MIDI 入力を持つ (インストゥルメントは発音、エフェクトは CC・プログラムチェンジ・MIDI ラーン)。
///   イベント出力があれば MIDI 出力も持つ (MIDI エフェクト、MIDI を出すインストゥルメント)。</item>
/// <item>メインのバスに加えて、補助のバス (サイドチェイン入力、追加の出力) もポートになる。補助のバスは、つながっているときだけ有効にする。</item>
/// <item>MIDI はブロックの中のサンプル位置を保って渡す。CC・ピッチベンド・プレッシャーは MIDI チャンネルごとに割り当てる。</item>
/// <item>プログラムチェンジは ProgramChangeRouter で振り分け、チャンネルごとにプログラム用パラメータを動かす。</item>
/// </list>
/// 読み込めなかった場合は、前回のポート構成を保ったまま無音のノードになる (接続が消えないようにするため)。
/// </summary>
public sealed class Vst3Node : ILatencyNode, IStatefulNode, IPluginNode, IConnectionAwareNode, IEngineStopAwareNode, IPanicAwareNode
{
    public const string TypeId = "plugin.vst3";

    const int MaxBlock = 8192;
    const int MaxPortsPerDirection = 32;

    readonly string _path;
    readonly string _classId;
    readonly IReadOnlyList<PortInfo>? _cachedPorts;
    readonly bool _cachedInstrument;
    byte[]? _pendingState;
    Vst3Module? _module;
    Vst3Plugin? _plugin;
    Vst3Editor? _editor;
    int _sampleRate;
    int _latency;

    // オーディオのポート番号 → (バス, チャンネル)。ポートの順 (種類と向きごと) と同じ並び。
    (int Bus, int Channel)[] _inputMap = [];
    (int Bus, int Channel)[] _outputMap = [];

    // チャンネル (0〜15) ごとのプログラム用パラメータと、そのプログラムの名前
    Vst3Parameter?[] _channelProgramParams = new Vst3Parameter?[16];
    IReadOnlyList<string>?[] _channelProgramNames = new IReadOnlyList<string>?[16];
    // MIDI ラーンのハンドル (番号) → パラメータ
    Vst3Parameter[] _learnParams = [];

    // MIDI 入力ポートの順番 → そのポートのイベント入力バスの番号。複数のポートを持つ音源 (S-MU2000 など) は、バスごとにポートを出す
    int[] _midiPortBuses = [0];

    /// <summary>2 つ目以降のポート (バス) の、チャンネルごとの状態。プログラムチェンジのルーターと MIDI ラーンは、最初のポートだけが使う。</summary>
    sealed class ExtraPortState
    {
        public Vst3Parameter?[] ProgramParams { get; } = new Vst3Parameter?[16];

        public int[] Msb { get; } = new int[16];

        public int[] Lsb { get; } = new int[16];
    }

    // バスの番号 → 状態 (最初のポート (バス 0) は null)
    ExtraPortState?[] _extraPorts = [];

    public Vst3Node(JsonObject settings)
    {
        _path = settings["path"]?.GetValue<string>() ?? "";
        _classId = settings["classId"]?.GetValue<string>() ?? "";
        Name = settings["name"]?.GetValue<string>() ?? Path.GetFileNameWithoutExtension(_path);
        _cachedInstrument = settings["instrument"]?.GetValue<bool>() ?? false;
        _cachedPorts = PortCache.Read(settings) ?? LegacyPorts(settings);
        if (settings["state"]?.GetValue<string>() is { Length: > 0 } state)
        {
            try { _pendingState = Convert.FromBase64String(state); }
            catch (FormatException) { StateWarning = Strings.Plugin_StateUnreadable; }
        }

        Control.DecisionHandler = ExecuteDecision;
        _sampleRate = NodeFactoryContext.SampleRate;
        Load();
        ApplyControlSettings(settings);
        Ports = BuildPorts();
    }

    /// <summary>ポートの構成が保存されていない古い保存ファイル用: チャンネル数だけから、メインのバスのポートを作る。</summary>
    static IReadOnlyList<PortInfo> LegacyPorts(JsonObject settings)
    {
        var instrument = settings["instrument"]?.GetValue<bool>() ?? false;
        var ports = new List<PortInfo> { PortInfo.MidiIn("midi", "MIDI") };
        if (!instrument) ports.AddRange(Enumerable.Range(0, NodeSettings.GetInt(settings, "audioIn", 2)).Select(i => PortInfo.AudioIn($"in{i + 1}", $"{i + 1}")));
        ports.AddRange(Enumerable.Range(0, NodeSettings.GetInt(settings, "audioOut", 2)).Select(i => PortInfo.AudioOut($"out{i + 1}", $"{i + 1}")));
        return ports;
    }

    public string Name { get; }

    public string FilePath => _path;

    public string Format => "VST3";

    public string PresetFilter => $"{Strings.Plugin_Vst3PresetFilter}|*.vstpreset|{Strings.Plugin_AllFilesFilter}|*.*";

    public string PresetExtension => ".vstpreset";

    public PluginControl Control { get; } = new();

    public IPluginControl ControlSurface => Control;

    /// <summary>読み込めなかった理由。読み込めていれば null。</summary>
    public string? Error { get; private set; }

    /// <summary>状態の復元に失敗したときの警告。</summary>
    public string? StateWarning { get; private set; }

    public bool IsLoaded => _plugin != null;

    public bool IsInstrument => _plugin?.IsInstrument ?? _cachedInstrument;

    public bool SupportsBypass => !IsInstrument;

    /// <summary>オーディオを持たず、イベントだけで動く MIDI エフェクトか。</summary>
    public bool IsMidiEffect => _plugin?.IsMidiEffect ?? false;

    /// <summary>オーディオのバスが今有効か (補助のバスは、つながっているときだけ有効になる)。読み込めていなければ false。</summary>
    public bool IsBusActive(bool input, int busIndex) => _plugin?.IsBusActive(input, busIndex) ?? false;

    public IReadOnlyList<PortInfo> Ports { get; }

    public int LatencySamples => Volatile.Read(ref _latency);

    public event EventHandler? LatencyChanged;

    /// <summary>プラグインを作り直したため、エディタなどが持っていた参照が無効になった。</summary>
    public event EventHandler? Reloaded;

    // ---- 読み込み ----

    void Load()
    {
        Unload();
        Error = null;
        try
        {
            var binary = PeInfo.ResolveVst3Binary(_path) ?? throw new FileNotFoundException($"プラグインが見つかりません: {_path}");
            var bitness = PeInfo.GetBitness(binary);
            if (bitness != (Environment.Is64BitProcess ? 64 : 32))
                throw new NotSupportedException(bitness == 32
                    ? Strings.Plugin_32BitNotSupported
                    : Strings.Plugin_WrongArchitecture);

            var module = Vst3Module.Load(_path);
            try
            {
                var info = module.GetClasses().FirstOrDefault(c => c.IsAudioModule && (_classId.Length == 0 || c.ClassId == _classId))
                    ?? throw new InvalidOperationException("プラグインの中に指定のクラスがありません");
                // ライブで使うので、処理モードをリアルタイムにする。メインのバスのチャンネル数は、ステレオ・モノラルに限らない
                var plugin = module.CreatePlugin(info, _sampleRate, MaxBlock, new Vst3PluginOptions { Realtime = true, AllowAnyChannelCount = true });
                _module = module;
                _plugin = plugin;
            }
            catch
            {
                module.Dispose();
                throw;
            }

            var p = _plugin!;
            Volatile.Write(ref _latency, (int)Math.Min(p.LatencySamples, int.MaxValue));
            p.LatencyChanged += OnPluginLatencyChanged;

            if (_pendingState != null)
            {
                try { p.LoadState(_pendingState); }
                catch (Exception ex) { StateWarning = string.Format(Strings.Plugin_StateRestoreFailed, ex.Message); }
            }
        }
        catch (Exception ex)
        {
            Error = ex.Message;
            Unload();
        }
    }

    void Unload()
    {
        var editor = _editor;
        _editor = null;
        editor?.Dispose();
        _hasEditor = null;

        var plugin = Interlocked.Exchange(ref _plugin, null);
        try
        {
            if (plugin != null)
            {
                plugin.LatencyChanged -= OnPluginLatencyChanged;
                plugin.Dispose();
            }
        }
        finally
        {
            // プラグインの後始末が失敗しても、DLL は手放す (破棄の例外は握りつぶされるので、残るとプロセスの終わりまで読み込まれたままになる)
            _module?.Dispose();
            _module = null;
            Volatile.Write(ref _latency, 0);
        }
    }

    void OnPluginLatencyChanged(object? sender, EventArgs e)
    {
        if (sender is Vst3Plugin p) Volatile.Write(ref _latency, (int)Math.Min(p.LatencySamples, int.MaxValue));
        LatencyChanged?.Invoke(this, EventArgs.Empty);
    }

    // ---- ポート ----

    /// <summary>
    /// プラグインのバスからポートを作る。メインのバスは従来どおり in1.. / out1.. 、補助のバスは in{バス}_{チャンネル} / out{バス}_{チャンネル}。
    /// 方向ごとに 32 ポートまで (多すぎるプラグインは、先頭のバスから)。
    /// </summary>
    IReadOnlyList<PortInfo> BuildPorts()
    {
        var plugin = _plugin;
        if (plugin == null) return _cachedPorts ?? LegacyPorts([]);

        // MIDI 入力は、イベント入力バス (ポート) ごとに 1 つ。バス 0 の ID は、今までどおり midi (保存ファイルの互換のため)。
        // バスが 1 つ以下のときは、今までどおり 1 つで、名前は「MIDI」
        var ports = new List<PortInfo>();
        var eventBuses = plugin.EventInputBuses;
        if (eventBuses.Count <= 1)
        {
            ports.Add(PortInfo.MidiIn("midi", "MIDI"));
            _midiPortBuses = [0];
        }
        else
        {
            foreach (var bus in eventBuses) ports.Add(PortInfo.MidiIn(bus.Index == 0 ? "midi" : $"midi{bus.Index + 1}", bus.Name));
            _midiPortBuses = [.. eventBuses.Select(b => b.Index)];
        }
        if (plugin.HasEventOutput) ports.Add(PortInfo.MidiOut("midiout", "MIDI"));

        var inputMap = new List<(int, int)>();
        foreach (var bus in plugin.InputBuses)
        {
            // インストゥルメントのメインの入力は使わない (音は MIDI で鳴らす)。補助の入力 (A/D 入力、サイドチェイン) は出す
            if (plugin.IsInstrument && !bus.IsAux) continue;
            for (int c = 0; c < bus.ChannelCount && inputMap.Count < MaxPortsPerDirection; c++)
            {
                var main = bus.Index == 0 && !bus.IsAux;
                ports.Add(PortInfo.AudioIn(main ? $"in{c + 1}" : $"in{bus.Index}_{c + 1}", main ? $"{c + 1}" : $"{bus.Name} {c + 1}"));
                inputMap.Add((bus.Index, c));
            }
        }

        var outputMap = new List<(int, int)>();
        foreach (var bus in plugin.OutputBuses)
        {
            for (int c = 0; c < bus.ChannelCount && outputMap.Count < MaxPortsPerDirection; c++)
            {
                var main = bus.Index == 0 && !bus.IsAux;
                ports.Add(PortInfo.AudioOut(main ? $"out{c + 1}" : $"out{bus.Index}_{c + 1}", main ? $"{c + 1}" : $"{bus.Name} {c + 1}"));
                outputMap.Add((bus.Index, c));
            }
        }

        _inputMap = [.. inputMap];
        _outputMap = [.. outputMap];
        return ports;
    }

    /// <summary>
    /// どのポートに接続がつながっているかに合わせて、補助のバスを有効・無効にする。サイドチェインは、つながっているときだけ有効にする
    /// (有効なのに無音の入力を「外部のキー信号が無音」と受け取るエフェクトがあるため)。メインのバスは常に有効。
    /// </summary>
    public void OnConnectionsChanged(IReadOnlySet<string> connectedInputPorts, IReadOnlySet<string> connectedOutputPorts)
    {
        if (_plugin is not { } plugin) return;
        SetAuxBuses(plugin, plugin.InputBuses, input: true, connectedInputPorts, "in");
        SetAuxBuses(plugin, plugin.OutputBuses, input: false, connectedOutputPorts, "out");
    }

    void SetAuxBuses(Vst3Plugin plugin, IReadOnlyList<Vst3BusInfo> buses, bool input, IReadOnlySet<string> connected, string prefix)
    {
        foreach (var bus in buses)
        {
            if (bus.Index == 0 && !bus.IsAux) continue; // メインのバスは触らない
            var wanted = Enumerable.Range(1, bus.ChannelCount).Any(c => connected.Contains($"{prefix}{bus.Index}_{c}"));
            if (plugin.IsBusActive(input, bus.Index) == wanted) continue;
            // バスの切り替えは、プラグインを止めて入れ直すので、そのノードの処理を止めた状態で行う
            Control.RunSuspendedOrThrow(() => plugin.SetBusActive(input, bus.Index, wanted));
        }
    }

    // ---- プログラムチェンジと MIDI ラーンの設定 ----

    /// <summary>設定のうち、プラグインを作り直さずに反映できるもの (プログラムチェンジ、MIDI ラーン) を反映する。</summary>
    void ApplyControlSettings(JsonObject settings)
    {
        var pc = ProgramChangeSettings.From(settings);
        BuildProgramMapping(pc);
        Control.Router.Settings = pc;

        var learnParams = new List<Vst3Parameter>();
        Control.Learn.SetBindings(MidiLearnMap.Read(settings), key =>
        {
            if (_plugin == null || !uint.TryParse(key, out var id) || !_plugin.Parameters.TryGetById(id, out var p) || p == null) return -1;
            learnParams.Add(p);
            return learnParams.Count - 1;
        });
        Volatile.Write(ref _learnParams, learnParams.ToArray());
    }

    public bool TryApplySettings(JsonObject settings)
    {
        // 「別プロセスで動かす」を選んだら、作り直してブリッジのノードにする
        if (BridgedPluginNode.IsBridgeRequested(settings)) return false;
        // 同じプラグインのままなら、作り直さずに制御の設定だけ反映する
        if (settings["path"]?.GetValue<string>() != _path || (settings["classId"]?.GetValue<string>() ?? "") != _classId) return false;
        ApplyControlSettings(settings);
        return true;
    }

    /// <summary>対応表は制御スレッドで構築し、既存の公開順でオーディオスレッドへ渡す。</summary>
    void BuildProgramMapping(ProgramChangeSettings settings)
    {
        var parameters = new Vst3Parameter?[16];
        var names = new IReadOnlyList<string>?[16];
        if (_plugin is { } plugin)
            (parameters, names) = Vst3ProgramMapping.Build(plugin.Parameters, plugin.Units, plugin.ProgramLists,
                ch => plugin.ProgramChangeParameterForChannel(ch), settings.ChannelParameters);
        Volatile.Write(ref _channelProgramNames, names);
        Volatile.Write(ref _channelProgramParams, parameters);
        BuildExtraPortPrograms();
    }

    /// <summary>2 つ目以降のポート (バス 1 以降) の、チャンネルごとのプログラム用パラメータ。プラグインが getUnitByBus で答えるものだけを使う。</summary>
    void BuildExtraPortPrograms()
    {
        var plugin = _plugin;
        var busCount = plugin == null ? 0 : plugin.EventInputBuses.Select(b => b.Index).DefaultIfEmpty(0).Max() + 1;
        var states = new ExtraPortState?[busCount];
        for (int bus = 1; bus < busCount; bus++)
        {
            var state = new ExtraPortState();
            for (int ch = 0; ch < 16; ch++) state.ProgramParams[ch] = plugin!.ProgramChangeParameterForChannel(ch, bus);
            states[bus] = state;
        }
        Volatile.Write(ref _extraPorts, states);
    }

    // ---- IProgramTarget (オーディオスレッドから) ----

    public bool HasProgramParameter(int channel) => Volatile.Read(ref _channelProgramParams)[channel] != null;

    public int ProgramCount(int channel) => Volatile.Read(ref _channelProgramParams)[channel] is { } p ? p.StepCount + 1 : 0;

    public string? ProgramName(int channel, int index)
    {
        var names = Volatile.Read(ref _channelProgramNames)[channel];
        return names != null && index >= 0 && index < names.Count ? names[index] : null;
    }

    public int CurrentProgram(int channel) =>
        Volatile.Read(ref _channelProgramParams)[channel] is { StepCount: > 0 } p ? (int)Math.Round(p.NormalizedValue * p.StepCount) : -1;

    /// <summary>チャンネル 1 のプログラム用パラメータの項目名 (なければ空)。</summary>
    public IReadOnlyList<string> GetProgramNames()
    {
        var count = ProgramCount(0);
        if (count < 2) return [];
        var names = new string[count];
        for (int i = 0; i < count; i++) names[i] = ProgramName(0, i) is { Length: > 0 } n ? n : string.Format(Strings.Plugin_ProgramFallbackName, i + 1);
        return names;
    }

    /// <summary>プログラム用パラメータが複数あれば、パートごとの音色 (マルチティンバー) とみなす (BuildProgramMapping と同じ見方)。</summary>
    public bool ProgramsArePresets => _plugin is not { } plugin || plugin.Parameters.Count(p => p.IsProgramChange) <= 1;

    public void SelectProgram(int index)
    {
        if (Volatile.Read(ref _channelProgramParams)[0] is not { } parameter || index < 0 || index > parameter.StepCount) return;
        parameter.NormalizedValue = parameter.StepCount > 0 ? index / (double)parameter.StepCount : 0;
    }

    public string ProgramSource(int channel) =>
        Volatile.Read(ref _channelProgramParams)[channel] is { } p
            ? string.Format(Strings.Plugin_SourceParameter, p.Title, p.StepCount + 1)
            : Strings.Plugin_SourceNoParameter;

    // ---- エンジンから ----

    public void Prepare(EngineFormat format)
    {
        if (_plugin == null || format.SampleRate == _sampleRate) return;
        // サンプルレートはプラグインを作るときに決まるので、変わったら作り直す (状態は引き継ぐ)
        _pendingState = SaveState();
        _sampleRate = format.SampleRate;
        var settings = new JsonObject();
        Control.Router.Settings.WriteTo(settings);
        MidiLearnMap.Write(settings, Control.Learn.Bindings);
        Load();
        ApplyControlSettings(settings);
        Reloaded?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// エンジンが止まった。プラグインを入れ直して (setActive の false → true)、鳴っていた声と残響を消す。
    /// 入れ直しで声を消さないプラグインのために、すべてのポートとチャンネルへ、サステインの解除・オールサウンドオフ・
    /// オールノートオフも送る (CC はパラメータに割り当てられているものだけ届く。次のブロックで渡る)。
    /// </summary>
    public void OnEngineStopped() => Silence();

    /// <summary>パニック: エンジンが止まったときと同じく、プラグインを入れ直して、全ポート・全チャンネルに音を止める CC を送る。</summary>
    public void Panic() => Silence();

    void Silence()
    {
        if (_plugin is not { } plugin) return;
        Control.RunSuspended(() =>
        {
            plugin.Reset();
            if (!plugin.AcceptsEvents) return;
            foreach (var bus in _midiPortBuses)
            {
                for (int channel = 0; channel < 16; channel++)
                {
                    plugin.EnqueueControlChange(channel, 64, 0, 0, bus);
                    plugin.EnqueueControlChange(channel, 120, 0, 0, bus);
                    plugin.EnqueueControlChange(channel, 123, 0, 0, bus);
                }
            }
        });
    }

    public void Process(ProcessContext context)
    {
        var plugin = Volatile.Read(ref _plugin);
        if (plugin == null) return;
        // 状態の読み込み中は処理しない (無音)
        if (!Control.TryEnterProcess()) return;
        try
        {
            // MIDI 入力ポートごとに、そのポートのバスへ渡す。最初のポート (バス 0) は、ルーターや MIDI ラーンを通す
            var busOfPort = _midiPortBuses;
            for (int port = 0; port < context.MidiInputs.Length; port++)
            {
                var midi = context.MidiInputs[port];
                var bus = port < busOfPort.Length ? busOfPort[port] : port;
                if (bus == 0)
                {
                    foreach (ref readonly var m in midi.Messages) HandleMidi(plugin, midi, m);
                }
                else
                {
                    foreach (ref readonly var m in midi.Messages) HandleExtraPortMidi(plugin, midi, m, bus);
                }
            }
            ProcessAudio(plugin, context);
            if (plugin.HasEventOutput && context.MidiOutputs.Length > 0)
            {
                foreach (var m in plugin.OutputMidiEvents) context.MidiOutputs[0].Add(new MidiMessage(m.SampleOffset, m.Status, m.Data1, m.Data2));
            }
        }
        finally
        {
            Control.ExitProcess();
        }
    }

    /// <summary>オーディオの受け渡し。プラグインのバッファへ直接書き込み、読み出す (インターリーブしない)。</summary>
    void ProcessAudio(Vst3Plugin plugin, ProcessContext context)
    {
        for (int offset = 0; offset < context.Frames; offset += MaxBlock)
        {
            var frames = Math.Min(MaxBlock, context.Frames - offset);
            // テンポと再生位置を渡す (プラグインのテンポ同期や、再生中かどうかの判断のため)。分けて処理するときは、その位置まで進める
            var time = context.Transport.Advanced(offset, context.SampleRate);
            plugin.SetMusicalContext(new Vst3MusicalContext(
                time.IsPlaying, time.PositionSamples, time.PositionPpq, time.BarStartPpq, time.Tempo, time.TimeSigNumerator, time.TimeSigDenominator));
            for (int i = 0; i < _inputMap.Length && i < context.AudioInputs.Length; i++)
            {
                var (bus, channel) = _inputMap[i];
                if (plugin.IsBusActive(true, bus)) context.AudioInputs[i].AsSpan(offset, frames).CopyTo(plugin.GetInputChannel(bus, channel));
            }

            plugin.ProcessPlanar(frames);

            for (int i = 0; i < _outputMap.Length && i < context.AudioOutputs.Length; i++)
            {
                var (bus, channel) = _outputMap[i];
                if (plugin.IsBusActive(false, bus)) plugin.GetOutputChannel(bus, channel).Slice(0, frames).CopyTo(context.AudioOutputs[i].AsSpan(offset, frames));
            }
        }
    }

    /// <summary>MIDI メッセージを、MIDI ラーン → プログラムチェンジのルーター → プラグイン、の順に振り分ける (オーディオスレッド)。</summary>
    void HandleMidi(Vst3Plugin plugin, MidiBuffer source, in MidiMessage m)
    {
        // SysEx (GM / GS / XG のリセットなど) は、VST3 の DataEvent (kMidiSysEx) として、本体ごと渡す
        if (m.IsSysEx)
        {
            if (plugin.AcceptsEvents) plugin.EnqueueSysEx(source.GetSysEx(m), m.Offset);
            return;
        }

        if (m.Command == 0xB0)
        {
            if (Control.Learn.Capture(m.Channel, m.Data1)) return;
            var handle = Control.Learn.Lookup(m.Channel, m.Data1);
            if (handle >= 0)
            {
                Volatile.Read(ref _learnParams)[handle].NormalizedValue = m.Data2 / 127.0;
                return;
            }
        }

        var decision = Control.Router.Handle(m, this);
        switch (decision.Action)
        {
            case ProgramAction.NotHandled:
                Dispatch(plugin, m);
                break;
            case ProgramAction.Forward when m.Command == 0xB0:
                // バンクセレクト: プラグインが CC として受け付けたかをルーターへ知らせる (受け付けたら、番号にバンクを足さない)
                Control.Router.ReportBankForwarded(m.Channel, plugin.EnqueueControlChange(m.Channel, m.Data1, m.Data2 / 127.0, m.Offset));
                break;
            case ProgramAction.Forward:
                if (decision.AllNotesOff && plugin.AcceptsEvents) plugin.AllNotesOff();
                plugin.EnqueueProgramChange(m.Data1, m.Offset);
                break;
            case ProgramAction.SetParameter or ProgramAction.SetProgram:
                if (Volatile.Read(ref _channelProgramParams)[decision.Channel] is { } parameter)
                {
                    if (decision.AllNotesOff && plugin.AcceptsEvents) plugin.AllNotesOff();
                    parameter.NormalizedValue = parameter.StepCount > 0 ? decision.Index / (double)parameter.StepCount : 0;
                }
                break;
            case ProgramAction.LoadMapEntry:
                if (decision.AllNotesOff && plugin.AcceptsEvents) plugin.AllNotesOff();
                Control.Post(decision);
                break;
        }
    }

    /// <summary>
    /// 2 つ目以降のポート (バス 1 以降) の MIDI を渡す。ノート・CC・SysEx などは、バスを指定してそのまま渡す。
    /// プログラムチェンジは、そのバスのチャンネルが属するユニットのプログラム用パラメータ (getUnitByBus で決まる) を設定する。
    /// バンクセレクトは、バスごと・チャンネルごとに覚えて、番号の計算に使う (最初のポートと同じ計算 ProgramChangeRouter.ProgramIndex)。
    /// </summary>
    void HandleExtraPortMidi(Vst3Plugin plugin, MidiBuffer source, in MidiMessage m, int bus)
    {
        if (m.IsSysEx)
        {
            if (plugin.AcceptsEvents) plugin.EnqueueSysEx(source.GetSysEx(m), m.Offset, bus);
            return;
        }
        if (!m.IsChannelMessage) return;

        var state = Volatile.Read(ref _extraPorts) is { } states && bus < states.Length ? states[bus] : null;
        if (m.Command == 0xB0 && m.Data1 is 0 or 32 && state != null)
        {
            if (m.Data1 == 0) state.Msb[m.Channel] = m.Data2 & 0x7F;
            else state.Lsb[m.Channel] = m.Data2 & 0x7F;
        }
        else if (m.Command == 0xC0)
        {
            if (state?.ProgramParams[m.Channel] is { } parameter)
            {
                var count = parameter.StepCount + 1;
                var index = ProgramChangeRouter.ProgramIndex(Control.Router.Settings.BankMode, state.Msb[m.Channel], state.Lsb[m.Channel], m.Data1 & 0x7F, count, false);
                if (index < count) parameter.NormalizedValue = parameter.StepCount > 0 ? index / (double)parameter.StepCount : 0;
            }
            return;
        }
        Dispatch(plugin, m, bus);
    }

    /// <summary>オーディオスレッドの外で行う作業 (画面スレッドで、オーディオの処理を止めた状態で呼ばれる)。</summary>
    void ExecuteDecision(ProgramDecision decision)
    {
        if (decision.Action != ProgramAction.LoadMapEntry || decision.Entry is not { } entry || _plugin is not { } plugin) return;
        if (entry.State is { Length: > 0 } state) plugin.LoadState(Convert.FromBase64String(state));
        else if (entry.File is { Length: > 0 } file) plugin.LoadPreset(file);
    }

    /// <summary>
    /// プログラムチェンジとバンクセレクト以外の MIDI メッセージをプラグインへ、ブロックの中のサンプル位置を保って渡す。
    /// ノートとポリフォニック・プレッシャーはイベントで (イベント入力のあるプラグインだけ)、CC・ピッチベンド・チャンネルプレッシャーは
    /// MIDI チャンネルごとの IMidiMapping を通してパラメータの変化にする。
    /// </summary>
    static void Dispatch(Vst3Plugin plugin, in MidiMessage m, int bus = 0)
    {
        var events = plugin.AcceptsEvents;
        switch (m.Command)
        {
            case 0x90 when events && m.Data2 > 0:
                plugin.EnqueueNoteOn(m.Data1, m.Data2 / 127f, m.Channel, m.Offset, bus);
                break;
            case 0x90 or 0x80 when events:
                plugin.EnqueueNoteOff(m.Data1, m.Data2 / 127f, m.Channel, m.Offset, bus);
                break;
            case 0xA0 when events:
                plugin.EnqueuePolyPressure(m.Data1, m.Data2 / 127f, m.Channel, m.Offset, bus);
                break;
            case 0xB0:
                plugin.EnqueueControlChange(m.Channel, m.Data1, m.Data2 / 127.0, m.Offset, bus);
                break;
            case 0xD0:
                plugin.EnqueueChannelPressure(m.Channel, m.Data1 / 127.0, m.Offset, bus);
                break;
            case 0xE0:
                plugin.EnqueuePitchBend(m.Channel, ((m.Data2 << 7) | m.Data1) / 16383.0, m.Offset, bus);
                break;
        }
    }

    // ---- 状態 ----

    public void CaptureState(JsonObject settings)
    {
        settings["path"] = _path;
        settings["classId"] = _classId;
        settings["name"] = Name;
        settings["instrument"] = IsInstrument;
        PortCache.Write(settings, Ports);
        // 読み込めなかったときは、前に保存されていた状態をそのまま残す
        // 処理が止まらず書き出せなかったときも、前の状態を残す
        if (SaveState() is { } state) settings["state"] = Convert.ToBase64String(state);
    }

    /// <summary>状態の書き出しで、オーディオの処理が終わるのを待つ長さ。</summary>
    static readonly TimeSpan s_stateTimeout = TimeSpan.FromSeconds(1);

    /// <summary>
    /// 状態を書き出す。getState は、オーディオの処理を止めてから呼ぶ (process の中で止まっている間に呼ぶと、固まるプラグインがある。
    /// <see cref="PluginControl.TryRunSuspended"/>)。処理が終わらなければ、書き出さずに null を返す。
    /// </summary>
    public byte[]? SaveState()
    {
        if (_plugin is not { } plugin) return null;
        if (Control.TryRunSuspended(plugin.SaveState, s_stateTimeout, out var state)) return state;
        AppLog.Warning("プラグイン", $"「{Name}」の処理が終わらないため、状態を書き出しませんでした (前の状態を使います)");
        return null;
    }

    Vst3Plugin Plugin => _plugin ?? throw new InvalidOperationException("プラグインを読み込めていません");

    public void SavePreset(string path)
    {
        var plugin = Plugin;
        // 中で getState を呼ぶので、処理を止める
        if (!Control.TryRunSuspended(() => { plugin.SavePreset(path); return 0; }, s_stateTimeout, out _))
            throw new InvalidOperationException("プラグインの処理が終わらないため、プリセットを保存できませんでした");
    }

    public void LoadPreset(string path)
    {
        var plugin = Plugin;
        Control.RunSuspendedOrThrow(() => plugin.LoadPreset(path));
    }

    public IReadOnlyList<PluginParameterInfo> GetParameters() =>
        _plugin?.Parameters.Where(p => !p.IsHidden && !p.IsReadOnly && !p.IsProgramChange)
            .Select(p => new PluginParameterInfo(p.Id.ToString(), p.Title)).ToList() ?? [];

    public IReadOnlyList<ParameterValue> GetParameterValues() =>
        _plugin?.Parameters.Where(p => !p.IsHidden && !p.IsReadOnly && !p.IsProgramChange)
            .Select(p => new ParameterValue(p.Id.ToString(), p.Title, p.NormalizedValue, p.DisplayValue, p.StepCount)).ToList() ?? [];

    public void SetParameterValue(string key, double value)
    {
        if (_plugin?.Parameters.FirstOrDefault(p => p.Id.ToString() == key) is { IsReadOnly: false } parameter)
            parameter.NormalizedValue = Math.Clamp(value, 0, 1);
    }

    // ---- エディタ ----

    // 実際に開こうとして、エディタがないと分かったら false (それまでは null で、スキャンの結果を使う)
    bool? _hasEditor;

    /// <summary>
    /// VST3 には「エディタを持つ」という印がないので、スキャンのときに別プロセスで確かめた結果を使う。不明なら、開けるものとして true を返す。
    /// ここでビューを作って確かめてはいけない (作ってすぐ捨てると、あとで落ちるプラグインがある。<see cref="PluginEditorTable"/>)。
    /// </summary>
    public bool HasEditor => _plugin != null && (_editor != null || (_hasEditor ?? PluginNodes.EditorTable.Find(_path, _classId) ?? true));

    /// <summary>エディタを作る (画面スレッド)。持っていない・読み込めていないときは null。使い終わったら ReleaseEditor。</summary>
    public IPluginEditor? CreateEditor()
    {
        if (_plugin == null || _editor != null) return null;
        Vst3PluginView? view = null;
        try
        {
            view = _plugin.CreateView();
        }
        catch (Exception ex)
        {
            // 有無が不明のまま開くことがあるので、作れないプラグインの例外を、画面の操作まで届かせない
            AppLog.Warning("プラグイン", $"「{Name}」のエディタを作れませんでした: {ex.Message}");
        }
        if (view == null)
        {
            _hasEditor = false;
            return null;
        }
        _editor = new Vst3Editor(view);
        return _editor;
    }

    public void ReleaseEditor(IPluginEditor editor)
    {
        if (!ReferenceEquals(_editor, editor)) return;
        _editor = null;
        editor.Dispose();
    }

    public void Dispose() => Unload();
}
