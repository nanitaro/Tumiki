// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Text;
using System.Text.Json.Nodes;
using Tumiki.Audio.Engine;
using Tumiki.Audio.Nodes;
using Tumiki.Clap;
using Tumiki.Clap.Interop;
using Tumiki.Core.Graph;
using Tumiki.Core.Logging;
using Tumiki.Plugins.Control;
using Tumiki.Plugins.Scanning;
using Tumiki.Plugins.Resources;

namespace Tumiki.Plugins;

/// <summary>
/// CLAP プラグイン 1 つ分のノード (プロセス内で動かす)。ひな形は Vst2Node。
/// どのプラグインも MIDI 入力を持つ (MIDI を受け取れないプラグインでも、MIDI ラーンに使う)。ノートのポートが 2 つ以上あれば、
/// ポートごとに MIDI 入力を出す (2 つ目以降は、MIDI ラーンとプログラムチェンジの振り分けを通さず、そのまま渡す)。
/// CLAP には「プログラム」がないので、preset-discovery で見つけたプリセットをプログラムとして扱う (プラグインが preset-load を持つときだけ)。
/// プログラムチェンジは、MIDI のまま渡すか、プリセットの読み込み (SetProgram の方式) か、プログラムマップ (状態の切り替え) か、無視する。
/// 読み込めなかった場合は、前回のポート構成を保ったまま無音のノードになる。
/// </summary>
public sealed class ClapNode : ILatencyNode, IStatefulNode, IPluginNode, IEngineStopAwareNode, IPanicAwareNode
{
    public const string TypeId = "plugin.clap";

    /// <summary>プラグインに伝える、1 回の処理の最大の長さ。エンジンのブロックがこれより長ければ、分けて処理する。</summary>
    const int MaxBlock = 8192;

    /// <summary>方向ごとのオーディオのポートの数の上限 (多すぎるプラグインは、先頭のポートから)。</summary>
    const int MaxPortsPerDirection = 32;

    readonly string _path;
    readonly string _pluginId;
    readonly PortLayout _cached;
    readonly IReadOnlyList<PortInfo>? _cachedPorts;
    byte[]? _pendingState;
    ClapPlugin? _plugin;
    ClapEditor? _editor;
    float _sampleRate;
    int _latency;
    bool _acceptsMidi;
    bool? _hasEditor;
    // Tumiki のオーディオのポートの番号 → (CLAP のポート, チャンネル)
    (int Port, int Channel)[] _inputMap = [];
    (int Port, int Channel)[] _outputMap = [];
    // MIDI ラーンのハンドル (番号) → パラメータ
    ClapParamDesc[] _learnParams = [];

    /// <summary>ポートの構成。読み込めなかったときのために、保存ファイルにも書いておく (キーは VST2 / VST3 と同じ)。</summary>
    sealed record PortLayout(int AudioIn, int AudioOut, bool MidiIn, bool MidiOut, bool Instrument);

    public ClapNode(JsonObject settings)
    {
        _path = settings["path"]?.GetValue<string>() ?? "";
        _pluginId = settings["classId"]?.GetValue<string>() ?? "";
        Name = settings["name"]?.GetValue<string>() ?? System.IO.Path.GetFileNameWithoutExtension(_path);
        _cachedPorts = PortCache.Read(settings);
        _cached = new PortLayout(
            NodeSettings.GetInt(settings, "audioIn", 2),
            NodeSettings.GetInt(settings, "audioOut", 2),
            settings["midiIn"]?.GetValue<bool>() ?? false,
            settings["midiOut"]?.GetValue<bool>() ?? false,
            settings["instrument"]?.GetValue<bool>() ?? false);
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

    public PluginControl Control { get; } = new();

    public IPluginControl ControlSurface => Control;

    /// <summary>設定のうち、プラグインを作り直さずに反映できるもの (プログラムチェンジ、MIDI ラーン) を反映する。</summary>
    void ApplyControlSettings(JsonObject settings)
    {
        Control.Router.Settings = ProgramChangeSettings.From(settings);
        var learnParams = new List<ClapParamDesc>();
        Control.Learn.SetBindings(MidiLearnMap.Read(settings), key =>
        {
            if (FindParam(key) is not { } param) return -1;
            learnParams.Add(param);
            return learnParams.Count - 1;
        });
        Volatile.Write(ref _learnParams, learnParams.ToArray());
    }

    public bool TryApplySettings(JsonObject settings)
    {
        // 「別プロセスで動かす」を選んだら、作り直してブリッジのノードにする
        if (BridgedPluginNode.IsBridgeRequested(settings)) return false;
        // 同じプラグインのままなら、作り直さずに制御の設定だけ反映する
        if (settings["path"]?.GetValue<string>() != _path || (settings["classId"]?.GetValue<string>() ?? "") != _pluginId) return false;
        ApplyControlSettings(settings);
        return true;
    }

    // ---- IProgramTarget ----
    // CLAP には「プログラム」がないので、preset-discovery で見つけたプリセットを、プログラムとして扱う
    // (エディタ窓の選択欄、汎用エディタ、プログラムチェンジの SetProgram の方式が、そのまま使える)。
    // 一覧は、読み込みのあと裏のスレッドで作る。できるまでは、プログラムなし。

    ClapPresetList _presets = ClapPresetList.Empty;
    int _currentPreset = -1;
    CancellationTokenSource? _indexCancel;

    /// <summary>preset-discovery の一覧 (できていなければ空)。</summary>
    public ClapPresetList Presets => Volatile.Read(ref _presets);

    /// <summary>一覧を作り終えたか (テストと画面の案内用)。</summary>
    public Task PresetIndexing { get; private set; } = Task.CompletedTask;

    public bool HasProgramParameter(int channel) => false;

    public int ProgramCount(int channel) => Presets.Count;

    public string? ProgramName(int channel, int index)
    {
        var presets = Presets;
        return index >= 0 && index < presets.Count ? presets.Names[index] : null;
    }

    public IReadOnlyList<string> GetProgramNames() => Presets.Names;

    /// <summary>index 番のプリセットを読み込む (画面スレッドから)。オーディオの処理を止めてから、preset-load を呼ぶ。</summary>
    public void SelectProgram(int index)
    {
        if (_plugin is not { } plugin || index < 0 || index >= Presets.Count) return;
        Control.RunSuspendedOrThrow(() => LoadPresetAt(plugin, index));
    }

    void LoadPresetAt(ClapPlugin plugin, int index)
    {
        var presets = Presets;
        if (index < 0 || index >= presets.Count) return;
        plugin.LoadPreset(presets.Presets[index]);
        Volatile.Write(ref _currentPreset, index);
    }

    public int CurrentProgram(int channel) => Volatile.Read(ref _currentPreset);

    public string ProgramSource(int channel)
    {
        var count = Presets.Count;
        return Control.Router.Settings.Mode switch
        {
            ProgramChangeMode.Map => Strings.Plugin_SourceMap,
            ProgramChangeMode.Ignore => Strings.Plugin_SourceIgnore,
            ProgramChangeMode.Parameter or ProgramChangeMode.SetProgram => count > 0 ? string.Format(Strings.Plugin_SourceClapPresets, count) : Strings.Plugin_SourceClapNoPresets,
            _ => !_acceptsMidi ? Strings.Plugin_SourceNoMidi : count > 0 ? string.Format(Strings.Plugin_SourcePassClapPresets, count) : Strings.Plugin_SourcePass,
        };
    }

    /// <summary>
    /// preset-discovery の一覧を、裏のスレッドで作る。ファクトリーはスレッドセーフなので、プラグインのインスタンスと同時に動いてよい。
    /// 途中でノードを捨てても DLL が外れないよう、一覧作りの間は、モジュールを自分でも持つ。
    /// </summary>
    void StartPresetIndexing(ClapPlugin plugin)
    {
        if (!plugin.HasPresetLoad) return;
        var module = ClapModule.Acquire(_path);
        var id = plugin.Descriptor.Id;
        var cancel = new CancellationTokenSource();
        _indexCancel = cancel;
        PresetIndexing = Task.Run(() =>
        {
            try
            {
                var result = ClapPresetDiscovery.Index(module, id, cancel.Token);
                if (cancel.IsCancellationRequested) return;
                Volatile.Write(ref _presets, new ClapPresetList(result.Presets));
                if (result.Truncated) AppLog.Warning("プラグイン", $"「{Name}」のプリセットが多い (または時間がかかる) ため、{result.Presets.Count} 個で打ち切りました");
                if (result.Errors.Count > 0) AppLog.Warning("プラグイン", $"「{Name}」のプリセットの一覧で、{result.Errors.Count} 件の失敗: {result.Errors[0]}");
            }
            catch (Exception ex)
            {
                AppLog.Warning("プラグイン", $"「{Name}」のプリセットの一覧を作れませんでした: {ex.Message}");
            }
            finally
            {
                module.Dispose();
            }
        });
    }

    /// <summary>プラグインの画面で選んだプリセット (preset-load の loaded) に、今の番号を合わせる。一覧になければ、どれも選んでいないことにする。</summary>
    void OnPresetLoaded(uint kind, string? location, string? loadKey)
    {
        var index = Presets.IndexOf(kind, location, loadKey);
        Volatile.Write(ref _currentPreset, index);
        if (index < 0) AppLog.Info("プラグイン", $"「{Name}」が、一覧にないプリセットを読み込んだと知らせてきました (種類 {kind}、{location ?? "場所なし"}、load_key {loadKey ?? "なし"})");
    }

    // ---- パラメータ ----

    ClapParamDesc? FindParam(string key)
    {
        if (_plugin is not { } plugin || !uint.TryParse(key, out var id)) return null;
        foreach (var p in plugin.GetParams())
            if (p.Id == id) return p;
        return null;
    }

    public IReadOnlyList<PluginParameterInfo> GetParameters()
    {
        if (_plugin is not { } plugin) return [];
        plugin.PumpMainThread();
        return [.. plugin.GetParams().Where(p => !p.IsHidden && !p.IsReadOnly).Select(p => new PluginParameterInfo(p.Id.ToString(), ParamName(p)))];
    }

    public IReadOnlyList<ParameterValue> GetParameterValues()
    {
        if (_plugin is not { } plugin) return [];
        plugin.PumpMainThread();
        var list = new List<ParameterValue>();
        foreach (var p in plugin.GetParams())
        {
            if (p.IsHidden) continue;
            var value = plugin.TryGetParamValue(p.Id, out var v) ? v : p.Default;
            var display = plugin.ParamValueToText(p.Id, value) ?? value.ToString("0.###");
            list.Add(new ParameterValue(p.Id.ToString(), ParamName(p), p.Normalize(value), display, p.Steps));
        }
        return list;
    }

    /// <summary>
    /// モジュール (「Osc 1/」や、Surge XT の「/Macros/」など) があれば、前後の / を取って、名前の前に付ける
    /// (同じ名前のパラメータが、いくつもあるプラグインが多いため)。
    /// </summary>
    static string ParamName(ClapParamDesc p) =>
        p.Module.Trim('/') is { Length: > 0 } module ? $"{module} / {p.Name}" : p.Name;

    /// <summary>
    /// パラメータの値 (0〜1) を設定する (画面スレッドから)。処理していれば次のブロックで、処理していなければ、
    /// オーディオの処理を止めて params.flush で渡す。
    /// </summary>
    public void SetParameterValue(string key, double value)
    {
        if (_plugin is not { } plugin || FindParam(key) is not { IsReadOnly: false } param) return;
        plugin.QueueParamValue(param.Id, param.Denormalize(value));
        if (!plugin.ProcessedRecently) Control.RunSuspended(plugin.FlushParams);
    }

    public string Name { get; }

    public string FilePath => _path;

    public string Format => "CLAP";

    public string? Error { get; private set; }

    public string? StateWarning { get; private set; }

    public bool IsLoaded => _plugin != null;

    public bool IsInstrument => _plugin != null ? Layout().Instrument : _cached.Instrument;

    public bool SupportsBypass => !IsInstrument;

    public IReadOnlyList<PortInfo> Ports { get; }

    public int LatencySamples => Volatile.Read(ref _latency);

    public event EventHandler? LatencyChanged;

    /// <summary>CLAP のプラグインは、サンプルレートが変わっても作り直さない (動かし直すだけ) ので、通知することはない。</summary>
    public event EventHandler? Reloaded { add { } remove { } }

    public const string PresetFileExtension = ".tumikiclap";

    public string PresetFilter => $"{string.Format(Strings.Plugin_ClapStateFilter, PresetFileExtension)}|*{PresetFileExtension}";

    public string PresetExtension => PresetFileExtension;

    // ---- 読み込み ----

    PortLayout Layout()
    {
        var plugin = _plugin!;
        return new PortLayout(
            _inputMap.Length,
            _outputMap.Length,
            plugin.NoteInputs.Count > 0,
            plugin.NoteOutputs.Count > 0,
            IsInstrumentPlugin(plugin));
    }

    /// <summary>features に instrument があるもの。書いていないものは、音の入力がなく、ノートを受けて音を出すものを音源とみなす。</summary>
    static bool IsInstrumentPlugin(ClapPlugin plugin) =>
        plugin.Descriptor.IsInstrument ||
        (!plugin.Descriptor.IsAudioEffect && plugin.AudioInputs.Count == 0 && plugin.NoteInputs.Count > 0 && plugin.AudioOutputs.Count > 0);

    void Load()
    {
        Error = null;
        try
        {
            if (!File.Exists(_path)) throw new FileNotFoundException($"プラグインが見つかりません: {_path}");
            var bitness = PeInfo.GetBitness(_path);
            if (bitness != (Environment.Is64BitProcess ? 64 : 32))
                throw new NotSupportedException("このプロセスでは読み込めない形式のプラグインです");

            var plugin = ClapPlugin.Load(_path, _pluginId);
            try
            {
                plugin.Log = OnPluginLog;
                // 状態は、動かす前に読み込む (動かしたあとでは、読み込みで内部を作り直すプラグインがある)
                if (_pendingState != null)
                {
                    try { plugin.LoadState(_pendingState); }
                    catch (Exception ex) { StateWarning = string.Format(Strings.Plugin_StateRestoreFailed, ex.Message); }
                }
                plugin.Activate(_sampleRate, MaxBlock);
                plugin.RestartRequested += OnRestartRequested;
                plugin.FlushRequested += OnFlushRequested;
                plugin.LatencyChanged += OnPluginLatencyChanged;
                plugin.PresetLoaded += OnPresetLoaded;
                _plugin = plugin;
                _acceptsMidi = plugin.NoteInputs.Count > 0;
                Volatile.Write(ref _latency, plugin.LatencySamples);
                StartPresetIndexing(plugin);
            }
            catch
            {
                plugin.Dispose();
                throw;
            }
        }
        catch (Exception ex)
        {
            Error = ex.Message;
            _plugin = null;
        }
    }

    void OnPluginLog(ClapLogSeverity severity, string message)
    {
        switch (severity)
        {
            case ClapLogSeverity.Warning:
                AppLog.Warning("プラグイン", $"「{Name}」: {message}");
                break;
            case ClapLogSeverity.Error or ClapLogSeverity.Fatal or ClapLogSeverity.HostMisbehaving or ClapLogSeverity.PluginMisbehaving:
                AppLog.Error("プラグイン", $"「{Name}」({severity}): {message}");
                break;
        }
    }

    /// <summary>プラグインが動かし直しを求めてきた (画面スレッド)。オーディオの処理を止めてから、動かし直す。</summary>
    void OnRestartRequested(object? sender, EventArgs e)
    {
        if (_plugin is { } plugin) Control.RunSuspended(plugin.Restart);
    }

    void OnFlushRequested(object? sender, EventArgs e)
    {
        if (_plugin is { } plugin) Control.RunSuspended(plugin.FlushParams);
    }

    void OnPluginLatencyChanged(object? sender, EventArgs e)
    {
        if (_plugin is not { } plugin) return;
        Volatile.Write(ref _latency, plugin.LatencySamples);
        LatencyChanged?.Invoke(this, EventArgs.Empty);
    }

    IReadOnlyList<PortInfo> BuildPorts()
    {
        if (_plugin is not { } plugin)
        {
            // 読み込めなかったときは、前回のポート (名前も) を保つ。なければ、覚えておいた数から作る
            if (_cachedPorts != null) return _cachedPorts;
            var cached = new List<PortInfo> { PortInfo.MidiIn("midi", "MIDI") };
            cached.AddRange(Enumerable.Range(0, _cached.AudioIn).Select(i => PortInfo.AudioIn($"in{i + 1}", $"{i + 1}")));
            if (_cached.MidiOut) cached.Add(PortInfo.MidiOut("midiout", "MIDI"));
            cached.AddRange(Enumerable.Range(0, _cached.AudioOut).Select(i => PortInfo.AudioOut($"out{i + 1}", $"{i + 1}")));
            return cached;
        }

        // MIDI 入力は、ノートのポートごとに 1 つ。最初の ID は、VST2 / VST3 と同じ midi。ポートが 1 つ以下なら、名前は「MIDI」
        var ports = new List<PortInfo>();
        var notes = plugin.NoteInputs;
        if (notes.Count <= 1) ports.Add(PortInfo.MidiIn("midi", "MIDI"));
        else
            for (int i = 0; i < notes.Count; i++)
                ports.Add(PortInfo.MidiIn(i == 0 ? "midi" : $"midi{i + 1}", notes[i].Name.Length > 0 ? notes[i].Name : $"MIDI {i + 1}"));
        if (plugin.NoteOutputs.Count > 0) ports.Add(PortInfo.MidiOut("midiout", "MIDI"));

        var instrument = IsInstrumentPlugin(plugin);
        var inputMap = new List<(int, int)>();
        for (int p = 0; p < plugin.AudioInputs.Count; p++)
        {
            var port = plugin.AudioInputs[p];
            // 音源のメインの入力は使わない (音は MIDI で鳴らす)。補助の入力 (サイドチェインなど) は出す
            if (instrument && port.IsMain) continue;
            // 最初のポートでも、音源のメインの印のないもの (S-MU2000 の A/D 入力など) は補助とみなして、ポートの名前を付ける。
            // エフェクトは、印を付けないプラグインもあるので、最初のポートをメインとみなす
            var main = p == 0 && (port.IsMain || !instrument);
            for (int c = 0; c < port.Channels && inputMap.Count < MaxPortsPerDirection; c++)
            {
                ports.Add(PortInfo.AudioIn(main ? $"in{c + 1}" : $"in{p}_{c + 1}", main ? $"{c + 1}" : $"{PortName(port, p)} {c + 1}"));
                inputMap.Add((p, c));
            }
        }

        var outputMap = new List<(int, int)>();
        for (int p = 0; p < plugin.AudioOutputs.Count; p++)
        {
            var port = plugin.AudioOutputs[p];
            for (int c = 0; c < port.Channels && outputMap.Count < MaxPortsPerDirection; c++)
            {
                var main = p == 0;
                ports.Add(PortInfo.AudioOut(main ? $"out{c + 1}" : $"out{p}_{c + 1}", main ? $"{c + 1}" : $"{PortName(port, p)} {c + 1}"));
                outputMap.Add((p, c));
            }
        }

        _inputMap = [.. inputMap];
        _outputMap = [.. outputMap];
        return ports;
    }

    static string PortName(ClapAudioPortDesc port, int index) => port.Name.Length > 0 ? port.Name : $"Bus {index + 1}";

    // ---- エンジンから ----

    public void Prepare(EngineFormat format)
    {
        var plugin = _plugin;
        if (plugin == null) return;
        plugin.PumpMainThread();
        if (Math.Abs(format.SampleRate - _sampleRate) < 0.5f && plugin.IsActive) return;
        // CLAP は、止めてからサンプルレートを渡し直して動かせばよい (作り直さなくてよい)
        _sampleRate = format.SampleRate;
        Control.RunSuspended(() =>
        {
            plugin.Activate(_sampleRate, MaxBlock);
            Volatile.Write(ref _latency, plugin.LatencySamples);
        });
        if (Control.LastError is { } error) AppLog.Warning("プラグイン", $"「{Name}」を動かし直せませんでした: {error}");
    }

    /// <summary>
    /// エンジンが止まった。プラグインの声と残響を消し (clap_plugin.reset)、処理も止める (次のブロックで始め直す)。
    /// それで声を消さないプラグインのために、全チャンネルへ、サステインの解除・オールノートオフ・オールサウンドオフも送る (次のブロックで渡る)。
    /// </summary>
    public void OnEngineStopped() => Silence(stopProcessing: true);

    /// <summary>パニック: エンジンは動いたまま、声と残響を消して、全チャンネルに音を止める CC を送る。</summary>
    public void Panic() => Silence(stopProcessing: false);

    void Silence(bool stopProcessing)
    {
        if (_plugin is not { } plugin) return;
        plugin.PumpMainThread();
        Control.RunSuspended(() =>
        {
            plugin.Reset();
            if (stopProcessing) plugin.StopProcessing();
            if (!_acceptsMidi) return;
            for (int channel = 0; channel < 16; channel++)
            {
                plugin.EnqueueMidi(0, 0, (byte)(0xB0 | channel), 64, 0);
                plugin.EnqueueMidi(0, 0, (byte)(0xB0 | channel), 123, 0);
                plugin.EnqueueMidi(0, 0, (byte)(0xB0 | channel), 120, 0);
            }
        });
    }

    public void Process(ProcessContext context)
    {
        var plugin = Volatile.Read(ref _plugin);
        if (plugin == null) return;
        // 状態の読み込みや動かし直しの間は処理しない (無音)
        if (!Control.TryEnterProcess()) return;
        try
        {
            ProcessCore(plugin, context);
        }
        finally
        {
            Control.ExitProcess();
        }
    }

    void ProcessCore(ClapPlugin plugin, ProcessContext context)
    {
        var inputMap = _inputMap;
        var outputMap = _outputMap;
        var midiOut = context.MidiOutputs.Length > 0 ? context.MidiOutputs[0] : null;

        for (int offset = 0; offset < context.Frames; offset += MaxBlock)
        {
            var frames = Math.Min(MaxBlock, context.Frames - offset);

            for (int i = 0; i < inputMap.Length && i < context.AudioInputs.Length; i++)
            {
                var (port, channel) = inputMap[i];
                var buffer = plugin.GetInputBuffer(port, channel);
                if (buffer.Length >= frames) context.AudioInputs[i].AsSpan(offset, frames).CopyTo(buffer);
            }

            for (int p = 0; p < context.MidiInputs.Length; p++)
            {
                var source = context.MidiInputs[p];
                foreach (ref readonly var m in source.Messages)
                {
                    if (m.Offset < offset || m.Offset >= offset + frames) continue;
                    if (p == 0) HandleMidi(plugin, source, m, m.Offset - offset);
                    else HandleExtraPortMidi(plugin, source, m, p, m.Offset - offset);
                }
            }

            var time = context.Transport.Advanced(offset, context.SampleRate);
            plugin.SetTransport(time.Tempo, time.IsPlaying, time.TimeSigNumerator, time.TimeSigDenominator, time.PositionSamples, time.PositionPpq);
            if (!plugin.Process(frames)) continue;

            for (int i = 0; i < outputMap.Length && i < context.AudioOutputs.Length; i++)
            {
                var (port, channel) = outputMap[i];
                var buffer = plugin.GetOutputBuffer(port, channel);
                if (buffer.Length >= frames) buffer[..frames].CopyTo(context.AudioOutputs[i].AsSpan(offset, frames));
            }

            if (midiOut != null)
            {
                foreach (ref readonly var m in plugin.MidiOut)
                    if (m.Port == 0) midiOut.Add(new MidiMessage(offset + m.Offset, m.Status, m.Data1, m.Data2));
            }
        }
    }

    /// <summary>最初のポートの MIDI を、MIDI ラーン → プログラムチェンジのルーター → プラグイン、の順に振り分ける (オーディオスレッド)。</summary>
    void HandleMidi(ClapPlugin plugin, MidiBuffer source, in MidiMessage m, int offset)
    {
        // SysEx (GM / GS / XG のリセットなど) は、本体ごと、そのまま渡す
        if (m.IsSysEx)
        {
            if (_acceptsMidi) plugin.EnqueueSysEx(offset, 0, source.GetSysEx(m));
            return;
        }
        // MIDI クロックとアクティブセンシングは、細かく連続して来るだけで、プラグインには要らない
        if (m.Status is 0xF8 or 0xFE) return;

        if (m.Command == 0xB0)
        {
            if (Control.Learn.Capture(m.Channel, m.Data1)) return;
            var handle = Control.Learn.Lookup(m.Channel, m.Data1);
            if (handle >= 0)
            {
                var param = Volatile.Read(ref _learnParams)[handle];
                plugin.EnqueueParam(offset, param.Id, param.Denormalize(m.Data2 / 127.0));
                return;
            }
        }

        var decision = Control.Router.Handle(m, this);
        switch (decision.Action)
        {
            case ProgramAction.NotHandled:
                Send(plugin, m, 0, offset);
                break;
            case ProgramAction.Forward when m.Command == 0xB0:
                Control.Router.ReportBankForwarded(m.Channel, false);
                Send(plugin, m, 0, offset);
                break;
            case ProgramAction.Forward:
                if (decision.AllNotesOff) AllNotesOff(plugin, m.Channel, offset);
                Send(plugin, m, 0, offset);
                break;
            case ProgramAction.SetProgram or ProgramAction.SetParameter or ProgramAction.LoadMapEntry:
                // プリセットや状態の読み込みは、オーディオスレッドの外で行う (SetParameter は CLAP にはないので、SetProgram と同じく扱う)
                if (decision.AllNotesOff) AllNotesOff(plugin, m.Channel, offset);
                Control.Post(decision);
                break;
        }
    }

    /// <summary>2 つ目以降のポートの MIDI は、ラーンもルーターも通さず、そのポートへそのまま渡す (オーディオスレッド)。</summary>
    void HandleExtraPortMidi(ClapPlugin plugin, MidiBuffer source, in MidiMessage m, int port, int offset)
    {
        if (m.IsSysEx) plugin.EnqueueSysEx(offset, port, source.GetSysEx(m));
        else if (m.Status is not (0xF8 or 0xFE)) Send(plugin, m, port, offset);
    }

    void Send(ClapPlugin plugin, in MidiMessage m, int port, int offset)
    {
        if (_acceptsMidi) plugin.EnqueueMidi(offset, port, m.Status, (byte)(m.Data1 & 0x7F), (byte)(m.Data2 & 0x7F));
    }

    /// <summary>そのチャンネルの音を止める (CC64 サステインの解除と CC123 All Notes Off)。</summary>
    void AllNotesOff(ClapPlugin plugin, int channel, int offset)
    {
        if (!_acceptsMidi) return;
        plugin.EnqueueMidi(offset, 0, (byte)(0xB0 | channel), 64, 0);
        plugin.EnqueueMidi(offset, 0, (byte)(0xB0 | channel), 123, 0);
    }

    /// <summary>オーディオスレッドの外で行う作業 (画面スレッドで、オーディオの処理を止めた状態で呼ばれる)。</summary>
    void ExecuteDecision(ProgramDecision decision)
    {
        if (_plugin is not { } plugin) return;
        switch (decision.Action)
        {
            case ProgramAction.SetProgram or ProgramAction.SetParameter:
                LoadPresetAt(plugin, decision.Index);
                break;
            case ProgramAction.LoadMapEntry when decision.Entry is { } entry:
                if (entry.State is { Length: > 0 } state) plugin.LoadState(Convert.FromBase64String(state));
                else if (entry.File is { Length: > 0 } file) plugin.LoadState(ReadPresetFile(plugin, file));
                break;
        }
    }

    // ---- 状態とプリセット ----

    /// <summary>状態の書き出しで、オーディオの処理が終わるのを待つ長さ。</summary>
    static readonly TimeSpan s_stateTimeout = TimeSpan.FromSeconds(1);

    /// <summary>
    /// 状態を書き出す。VST3 の getState と同じく、オーディオの処理を止めてから呼ぶ (<see cref="PluginControl.TryRunSuspended"/>)。
    /// 処理が終わらなければ、書き出さずに null を返す。
    /// </summary>
    public byte[]? SaveState()
    {
        if (_plugin is not { } plugin) return null;
        plugin.PumpMainThread();
        if (Control.TryRunSuspended(plugin.SaveState, s_stateTimeout, out var state)) return state;
        AppLog.Warning("プラグイン", $"「{Name}」の処理が終わらないため、状態を書き出しませんでした (前の状態を使います)");
        return null;
    }

    public void CaptureState(JsonObject settings)
    {
        var layout = _plugin != null ? Layout() : _cached;
        settings["path"] = _path;
        settings["classId"] = _pluginId;
        settings["name"] = Name;
        settings["audioIn"] = layout.AudioIn;
        settings["audioOut"] = layout.AudioOut;
        settings["midiIn"] = layout.MidiIn;
        settings["midiOut"] = layout.MidiOut;
        settings["instrument"] = layout.Instrument;
        PortCache.Write(settings, Ports);
        // 読み込めなかったとき・処理が止まらず書き出せなかったときは、前に保存されていた状態をそのまま残す
        if (SaveState() is { } state) settings["state"] = Convert.ToBase64String(state);
    }

    ClapPlugin Plugin => _plugin ?? throw new InvalidOperationException("プラグインを読み込めていません");

    // プリセットのファイル: 印 "TCLP"、版 (1)、プラグイン ID の長さと UTF-8、状態のバイト列。CLAP には決まったプリセットの形式がないため、独自の形式にしている
    static ReadOnlySpan<byte> PresetMagic => "TCLP"u8;
    const int PresetVersion = 1;

    public void SavePreset(string path)
    {
        var plugin = Plugin;
        if (!Control.TryRunSuspended(plugin.SaveState, s_stateTimeout, out var state) || state == null)
            throw new InvalidOperationException("プラグインの処理が終わらないか、状態を書き出せないため、プリセットを保存できませんでした");
        var id = Encoding.UTF8.GetBytes(plugin.Descriptor.Id);
        using var stream = File.Create(path);
        using var writer = new BinaryWriter(stream);
        writer.Write(PresetMagic);
        writer.Write(PresetVersion);
        writer.Write(id.Length);
        writer.Write(id);
        writer.Write(state);
    }

    public void LoadPreset(string path)
    {
        var plugin = Plugin;
        var state = ReadPresetFile(plugin, path);
        Control.RunSuspendedOrThrow(() => plugin.LoadState(state));
    }

    static byte[] ReadPresetFile(ClapPlugin plugin, string path)
    {
        var bytes = File.ReadAllBytes(path);
        if (bytes.Length < 12 || !bytes.AsSpan(0, 4).SequenceEqual(PresetMagic)) throw new InvalidDataException("CLAP のプリセットではありません");
        if (BitConverter.ToInt32(bytes, 4) != PresetVersion) throw new InvalidDataException("対応していない版のプリセットです");
        var idLength = BitConverter.ToInt32(bytes, 8);
        if (idLength < 0 || 12 + idLength > bytes.Length) throw new InvalidDataException("プリセットが壊れています");
        var id = Encoding.UTF8.GetString(bytes, 12, idLength);
        if (id != plugin.Descriptor.Id) throw new InvalidDataException("別のプラグインのプリセットです");
        return bytes[(12 + idLength)..];
    }

    // ---- エディタ ----

    public bool HasEditor => _hasEditor ??= _plugin?.HasGui ?? false;

    public IPluginEditor? CreateEditor()
    {
        if (_plugin is not { } plugin || _editor != null || !HasEditor) return null;
        plugin.PumpMainThread();
        try
        {
            _editor = new ClapEditor(plugin);
        }
        catch (Exception ex)
        {
            AppLog.Warning("プラグイン", $"「{Name}」のエディタを作れませんでした: {ex.Message}");
            return null;
        }
        return _editor;
    }

    public void ReleaseEditor(IPluginEditor editor)
    {
        if (!ReferenceEquals(_editor, editor)) return;
        _editor = null;
        editor.Dispose();
    }

    public void Dispose()
    {
        var editor = _editor;
        _editor = null;
        editor?.Dispose();

        _indexCancel?.Cancel();
        var plugin = Interlocked.Exchange(ref _plugin, null);
        if (plugin != null)
        {
            plugin.PresetLoaded -= OnPresetLoaded;
            plugin.RestartRequested -= OnRestartRequested;
            plugin.FlushRequested -= OnFlushRequested;
            plugin.LatencyChanged -= OnPluginLatencyChanged;
            plugin.Dispose();
        }
    }
}
