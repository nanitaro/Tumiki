// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json.Nodes;
using Tumiki.Audio.Engine;
using Tumiki.Audio.Nodes;
using Tumiki.Core.Graph;
using Tumiki.Core.Logging;
using Tumiki.Lv2;
using Tumiki.Plugins.Control;
using Tumiki.Plugins.Scanning;
using Tumiki.Plugins.Resources;

namespace Tumiki.Plugins;

/// <summary>
/// LV2 プラグイン 1 つ分のノード (プロセス内で動かす)。エフェクト、音源、MIDI エフェクトのどれも、このノード。ひな形は ClapNode。
/// 設定の path はバンドルのフォルダ、classId はプラグインの URI。64bit 版と 32bit 版は URI が同じなので、必ず両方で見分ける。
/// どのプラグインも MIDI 入力を持つ (MIDI を受け取れないプラグインでも、MIDI ラーンに使う)。
/// 「プログラム」は、LV2 のプリセット。プリセットが 1 つもなければ、プラグインに内蔵のプログラム (KXStudio の programs 拡張)。
/// 読み込めなかった場合は、前回のポート構成を保ったまま無音のノードになる。
/// </summary>
public sealed partial class Lv2Node : ILatencyNode, IStatefulNode, IPluginNode, IEngineStopAwareNode, IPanicAwareNode
{
    public const string TypeId = "plugin.lv2";

    /// <summary>プラグインに伝える、1 回の処理の最大の長さ。エンジンのブロックがこれより長ければ、分けて処理する。</summary>
    const int MaxBlock = 8192;

    const int MaxPortsPerDirection = 32;

    readonly string _path;
    readonly string _uri;
    readonly PortLayout _cached;
    readonly IReadOnlyList<PortInfo>? _cachedPorts;
    byte[]? _pendingState;
    // プラグインを作ったときに、スレッドが DPI 非対応の扱いだったか (PluginForUi)
    bool _loadedUnaware;

    /// <summary>テスト用: 今のプラグインを、DPI 非対応の扱いの中で作ったか。</summary>
    internal bool LoadedDpiUnaware => _loadedUnaware;
    Lv2Plugin? _plugin;
    Lv2Editor? _editor;
    float _sampleRate;
    int _latency;
    bool _acceptsMidi;
    // MIDI ラーンのハンドル (番号) → パラメータ
    Lv2Parameter[] _learnParams = [];

    /// <summary>ポートの構成。読み込めなかったときのために、保存ファイルにも書いておく (キーは VST2 / VST3 と同じ)。</summary>
    sealed record PortLayout(int AudioIn, int AudioOut, bool MidiIn, bool MidiOut, bool Instrument);

    public Lv2Node(JsonObject settings)
    {
        _path = settings["path"]?.GetValue<string>() ?? "";
        _uri = settings["classId"]?.GetValue<string>() ?? "";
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
        if (_plugin != null) StartPresetIndexing();
        ApplyControlSettings(settings);
        Ports = BuildPorts();
    }

    public PluginControl Control { get; } = new();

    public IPluginControl ControlSurface => Control;

    /// <summary>設定のうち、プラグインを作り直さずに反映できるもの (プログラムチェンジ、MIDI ラーン) を反映する。</summary>
    void ApplyControlSettings(JsonObject settings)
    {
        Control.Router.Settings = ProgramChangeSettings.From(settings);
        var learnParams = new List<Lv2Parameter>();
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
        if (settings["path"]?.GetValue<string>() != _path || (settings["classId"]?.GetValue<string>() ?? "") != _uri) return false;
        ApplyControlSettings(settings);
        return true;
    }

    // ---- IProgramTarget ----

    /// <summary>プログラムの一覧 (名前と、選んだときにすること)。作ったあとは変えない (差し替える)。</summary>
    sealed record ProgramList(IReadOnlyList<string> Names, IReadOnlyList<Action<Lv2Plugin>> Select)
    {
        public static ProgramList Empty { get; } = new([], []);
    }

    ProgramList _programs = ProgramList.Empty;
    int _currentProgram = -1;
    CancellationTokenSource? _indexCancel;

    ProgramList Programs => Volatile.Read(ref _programs);

    /// <summary>プリセットの一覧を作り終えたか (テスト用)。</summary>
    public Task PresetIndexing { get; private set; } = Task.CompletedTask;

    public bool HasProgramParameter(int channel) => false;

    public int ProgramCount(int channel) => Programs.Names.Count;

    public string? ProgramName(int channel, int index)
    {
        var names = Programs.Names;
        return index >= 0 && index < names.Count ? names[index] : null;
    }

    public IReadOnlyList<string> GetProgramNames() => Programs.Names;

    /// <summary>index 番のプリセット (プログラム) にする (画面スレッドから)。オーディオの処理を止めてから行う。</summary>
    public void SelectProgram(int index)
    {
        if (_plugin is not { } plugin || index < 0 || index >= Programs.Names.Count) return;
        Control.RunSuspendedOrThrow(() => SelectProgramAt(plugin, index));
    }

    void SelectProgramAt(Lv2Plugin plugin, int index)
    {
        var programs = Programs;
        if (index < 0 || index >= programs.Select.Count) return;
        programs.Select[index](plugin);
        Volatile.Write(ref _currentProgram, index);
    }

    public int CurrentProgram(int channel) => Volatile.Read(ref _currentProgram);

    public string ProgramSource(int channel)
    {
        var count = Programs.Names.Count;
        return Control.Router.Settings.Mode switch
        {
            ProgramChangeMode.Map => Strings.Plugin_SourceMap,
            ProgramChangeMode.Ignore => Strings.Plugin_SourceIgnore,
            ProgramChangeMode.Parameter or ProgramChangeMode.SetProgram => count > 0 ? string.Format(Strings.Plugin_SourceLv2Presets, count) : Strings.Plugin_SourceLv2NoPresets,
            _ => !_acceptsMidi ? Strings.Plugin_SourceNoMidi : count > 0 ? string.Format(Strings.Plugin_SourcePassLv2Presets, count) : Strings.Plugin_SourcePass,
        };
    }

    /// <summary>
    /// 内蔵のプログラムを先に入れておき、プリセットの一覧は裏のスレッドで作る (.ttl を読むだけで、プラグインには触らない)。
    /// プリセットがあれば、そちらに差し替える。
    /// </summary>
    void StartPresetIndexing()
    {
        try
        {
            var builtin = _plugin!.GetPrograms();
            if (builtin.Count > 0)
                Volatile.Write(ref _programs, new ProgramList(UniqueNames(builtin.Select(p => p.Name.Length > 0 ? p.Name : $"{p.Bank}:{p.Program}")),
                    [.. builtin.Select(p => (Action<Lv2Plugin>)(plugin => plugin.SelectProgram(p.Bank, p.Program)))]));
        }
        catch (Exception ex)
        {
            AppLog.Warning("プラグイン", $"「{Name}」のプログラムの一覧を読めませんでした: {ex.Message}");
        }

        var cancel = new CancellationTokenSource();
        _indexCancel = cancel;
        PresetIndexing = Task.Run(() =>
        {
            try
            {
                var presets = Lv2Presets.Find(_path, _uri, cancel.Token);
                if (presets.Count == 0 || cancel.IsCancellationRequested) return;
                Volatile.Write(ref _programs, new ProgramList(UniqueNames(presets.Select(p => p.Name)),
                    [.. presets.Select(p => (Action<Lv2Plugin>)(plugin => plugin.LoadPreset(p)))]));
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                AppLog.Warning("プラグイン", $"「{Name}」のプリセットの一覧を作れませんでした: {ex.Message}");
            }
        });
    }

    /// <summary>同じ名前は、選択欄で見分けられないので、番号を添える。</summary>
    static string[] UniqueNames(IEnumerable<string> names)
    {
        var seen = new Dictionary<string, int>(StringComparer.CurrentCultureIgnoreCase);
        return [.. names.Select(name =>
        {
            var count = seen[name] = seen.GetValueOrDefault(name) + 1;
            return count > 1 ? $"{name} ({count})" : name;
        })];
    }

    // ---- パラメータ ----

    Lv2Parameter? FindParam(string key) => _plugin?.Parameters.FirstOrDefault(p => p.Key == key);

    public IReadOnlyList<PluginParameterInfo> GetParameters() =>
        _plugin is { } plugin ? [.. plugin.Parameters.Select(p => new PluginParameterInfo(p.Key, p.Name))] : [];

    public IReadOnlyList<ParameterValue> GetParameterValues()
    {
        if (_plugin is not { } plugin) return [];
        return [.. plugin.Parameters.Select(p =>
        {
            var value = plugin.GetValue(p);
            return new ParameterValue(p.Key, p.Name, p.Normalize(value), p.Format(value), p.Steps);
        })];
    }

    /// <summary>
    /// パラメータの値 (0〜1) を設定する (画面スレッドから)。処理していなければ、長さ 0 で動かして、プラグインに届ける
    /// (patch のメッセージを渡し、値で変わる遅延も受け取るため)。
    /// </summary>
    public void SetParameterValue(string key, double value)
    {
        if (_plugin is not { } plugin || FindParam(key) is not { } param) return;
        plugin.SetValue(param, param.Denormalize(value));
        if (!plugin.ProcessedRecently) Control.RunSuspended(plugin.RunIdle);
    }

    public string Name { get; }

    public string FilePath => _path;

    public string Format => "LV2";

    public string? Error { get; private set; }

    public string? StateWarning { get; private set; }

    public bool IsLoaded => _plugin != null;

    public bool IsInstrument => _plugin?.Info.IsInstrument ?? _cached.Instrument;

    public bool SupportsBypass => !IsInstrument;

    public IReadOnlyList<PortInfo> Ports { get; }

    public int LatencySamples => Volatile.Read(ref _latency);

    public event EventHandler? LatencyChanged;

    /// <summary>サンプルレートが変わってプラグインを作り直したため、エディタなどが持っていた参照が無効になった。</summary>
    public event EventHandler? Reloaded;

    public const string PresetFileExtension = ".tumikilv2";

    public string PresetFilter => $"{string.Format(Strings.Plugin_Lv2StateFilter, PresetFileExtension)}|*{PresetFileExtension}";

    public string PresetExtension => PresetFileExtension;

    // ---- 読み込み ----

    /// <param name="keepEditor">エディタを残す (画面を開く途中で、DPI の扱いを合わせて作り直すとき)。</param>
    void Load(bool keepEditor = false)
    {
        Unload(keepEditor);
        Error = null;
        _loadedUnaware = ThreadIsDpiUnaware();
        try
        {
            if (!Directory.Exists(_path)) throw new DirectoryNotFoundException($"プラグインが見つかりません: {_path}");
            if (Lv2Bundle.FindBinary(_path, _uri) is { } binary && File.Exists(binary) && PeInfo.GetBitness(binary) != (Environment.Is64BitProcess ? 64 : 32))
                throw new NotSupportedException("このプロセスでは読み込めない形式のプラグインです");

            var plugin = Lv2Plugin.Load(_path, _uri, _sampleRate, MaxBlock, OnPluginLog);
            if (_pendingState != null)
            {
                try
                {
                    plugin.LoadState(_pendingState);
                    // 状態で変わった遅延を受け取る
                    plugin.RunIdle();
                }
                catch (Exception ex) { StateWarning = string.Format(Strings.Plugin_StateRestoreFailed, ex.Message); }
            }
            plugin.LatencyChanged += OnPluginLatencyChanged;
            Volatile.Write(ref _latency, plugin.LatencySamples);
            _acceptsMidi = plugin.MidiInputs.Count > 0;
            Volatile.Write(ref _plugin, plugin);
        }
        catch (Exception ex)
        {
            Error = ex.Message;
        }
    }

    void Unload(bool keepEditor = false)
    {
        if (!keepEditor)
        {
            var editor = _editor;
            _editor = null;
            editor?.Dispose();
        }

        var plugin = Interlocked.Exchange(ref _plugin, null);
        if (plugin == null) return;
        plugin.LatencyChanged -= OnPluginLatencyChanged;
        plugin.Dispose();
        Volatile.Write(ref _latency, 0);
    }

    void OnPluginLog(Lv2LogLevel level, string message)
    {
        if (level == Lv2LogLevel.Error) AppLog.Error("プラグイン", $"「{Name}」: {message}");
        else if (level == Lv2LogLevel.Warning) AppLog.Warning("プラグイン", $"「{Name}」: {message}");
    }

    void OnPluginLatencyChanged(object? sender, EventArgs e)
    {
        if (sender is not Lv2Plugin plugin || !ReferenceEquals(plugin, Volatile.Read(ref _plugin))) return;
        if (Interlocked.Exchange(ref _latency, plugin.LatencySamples) != plugin.LatencySamples) LatencyChanged?.Invoke(this, EventArgs.Empty);
    }

    IReadOnlyList<PortInfo> BuildPorts()
    {
        var ports = new List<PortInfo>();
        if (_plugin is not { } plugin)
        {
            // 読み込めなかったときは、前回のポート (名前も) を保つ。なければ、覚えておいた数から作る
            if (_cachedPorts != null) return _cachedPorts;
            ports.Add(PortInfo.MidiIn("midi", "MIDI"));
            if (_cached.MidiOut) ports.Add(PortInfo.MidiOut("midiout", "MIDI"));
            ports.AddRange(Enumerable.Range(1, _cached.AudioIn).Select(i => PortInfo.AudioIn($"in{i}", $"{i}")));
            ports.AddRange(Enumerable.Range(1, _cached.AudioOut).Select(i => PortInfo.AudioOut($"out{i}", $"{i}")));
            return ports;
        }

        // MIDI 入力は、MIDI を受けるポートごとに 1 つ。最初の ID は、ほかの形式と同じ midi
        var midi = plugin.MidiInputs;
        if (midi.Count <= 1) ports.Add(PortInfo.MidiIn("midi", "MIDI"));
        else
            for (int i = 0; i < midi.Count; i++) ports.Add(PortInfo.MidiIn(i == 0 ? "midi" : $"midi{i + 1}", midi[i].Name));
        if (plugin.MidiOutputs.Count > 0) ports.Add(PortInfo.MidiOut("midiout", "MIDI"));

        // LV2 の音のポートは、1 本が 1 チャンネル。2 本までは番号、3 本以上は、どれが何か分かるように、ポートの名前を付ける
        static string PortName(IReadOnlyList<Lv2PortInfo> list, int i) => list.Count <= 2 ? $"{i + 1}" : list[i].Name;
        for (int i = 0; i < plugin.AudioInputs.Count && i < MaxPortsPerDirection; i++) ports.Add(PortInfo.AudioIn($"in{i + 1}", PortName(plugin.AudioInputs, i)));
        for (int i = 0; i < plugin.AudioOutputs.Count && i < MaxPortsPerDirection; i++) ports.Add(PortInfo.AudioOut($"out{i + 1}", PortName(plugin.AudioOutputs, i)));
        return ports;
    }

    // ---- エンジンから ----

    public void Prepare(EngineFormat format)
    {
        if (_plugin == null || format.SampleRate == _sampleRate) return;
        // サンプルレートはプラグインを作るときに決まるので、変わったら作り直す (状態は引き継ぐ)
        var state = SaveState();
        _sampleRate = format.SampleRate;
        Reload(state, keepEditor: false);
        Reloaded?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>状態とプログラムチェンジ・MIDI ラーンの設定を引き継いで、プラグインを作り直す。</summary>
    void Reload(byte[]? state, bool keepEditor)
    {
        _pendingState = state ?? _pendingState;
        var settings = new JsonObject();
        Control.Router.Settings.WriteTo(settings);
        MidiLearnMap.Write(settings, Control.Learn.Bindings);
        Load(keepEditor);
        ApplyControlSettings(settings);
    }

    /// <summary>
    /// 画面を開く直前に呼ぶ (画面スレッド。表示スケールに合わせた DPI の扱いの中)。プラグインを作ったときと DPI の扱いが違えば、作り直してから返す。
    /// JUCE 製の画面 (ADLplug など) は、プラグインを作ったときの DPI の扱いで画面の倍率を覚える。普通に作ったまま「Windows に拡大させる」
    /// (DPI 非対応の子窓) に載せると、絵が 2/3 に縮んで、窓の左上にしか描かれない。DPI 非対応の扱いの中で作り直すと、Windows がきれいに拡大する。
    /// 逆に、DPI 非対応で作ったまま普通の窓に載せると、描き方が崩れる。そのため、どちらの向きでも合わせる。
    /// </summary>
    Lv2Plugin? PluginForUi()
    {
        if (_plugin == null || _loadedUnaware == ThreadIsDpiUnaware()) return _plugin;
        var state = SaveState();
        Control.RunSuspendedOrThrow(() => Reload(state, keepEditor: true));
        if (_plugin == null) throw new InvalidOperationException(Error ?? "プラグインを作り直せませんでした");
        return _plugin;
    }

    static bool ThreadIsDpiUnaware()
    {
        try
        {
            return GetAwarenessFromDpiAwarenessContext(GetThreadDpiAwarenessContext()) == 0;
        }
        catch (EntryPointNotFoundException)
        {
            return false;
        }
    }

    [LibraryImport("user32.dll")]
    private static partial nint GetThreadDpiAwarenessContext();

    [LibraryImport("user32.dll")]
    private static partial int GetAwarenessFromDpiAwarenessContext(nint context);

    /// <summary>
    /// エンジンが止まった。プラグインを入れ直して (deactivate → activate)、声と残響を消す。
    /// それで声を消さない音源のために、全チャンネルへ、サステインの解除・オールノートオフ・オールサウンドオフも送る (次のブロックで渡る)。
    /// </summary>
    public void OnEngineStopped() => Silence();

    /// <summary>パニック: エンジンが止まったときと同じ。</summary>
    public void Panic() => Silence();

    void Silence()
    {
        if (_plugin is not { } plugin) return;
        Control.RunSuspended(() =>
        {
            plugin.Reset();
            // MIDI エフェクトにも送る: 出したままのノートを、先につないだ音源で止めるため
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

    void ProcessCore(Lv2Plugin plugin, ProcessContext context)
    {
        var inputs = Math.Min(plugin.AudioInputs.Count, context.AudioInputs.Length);
        var outputs = Math.Min(plugin.AudioOutputs.Count, context.AudioOutputs.Length);
        var midiOut = context.MidiOutputs.Length > 0 ? context.MidiOutputs[0] : null;

        for (int offset = 0; offset < context.Frames; offset += MaxBlock)
        {
            var frames = Math.Min(MaxBlock, context.Frames - offset);
            for (int i = 0; i < inputs; i++) context.AudioInputs[i].AsSpan(offset, frames).CopyTo(plugin.GetInputBuffer(i));

            for (int p = 0; p < context.MidiInputs.Length; p++)
            {
                var source = context.MidiInputs[p];
                foreach (ref readonly var m in source.Messages)
                {
                    if (m.Offset < offset || m.Offset >= offset + frames) continue;
                    if (p == 0) HandleMidi(plugin, source, m, m.Offset - offset);
                    else Send(plugin, source, m, p, m.Offset - offset);
                }
            }

            var time = context.Transport.Advanced(offset, context.SampleRate);
            plugin.SetTransport(time.Tempo, time.IsPlaying, time.TimeSigNumerator, time.TimeSigDenominator, time.PositionSamples, time.PositionPpq);
            if (!plugin.Process(frames)) continue;

            for (int i = 0; i < outputs; i++) plugin.GetOutputBuffer(i)[..frames].CopyTo(context.AudioOutputs[i].AsSpan(offset, frames));
            if (midiOut == null) continue;
            for (int i = 0; i < plugin.MidiOutCount; i++)
            {
                var data = plugin.GetMidiOut(i, out var at);
                if (data[0] == MidiMessage.SysExStatus) midiOut.AddSysEx(offset + at, data);
                else if (data[0] >= 0x80 && data.Length <= 3) midiOut.Add(new MidiMessage(offset + at, data[0], data.Length > 1 ? data[1] : (byte)0, data.Length > 2 ? data[2] : (byte)0));
            }
        }
    }

    /// <summary>最初のポートの MIDI を、MIDI ラーン → プログラムチェンジのルーター → プラグイン、の順に振り分ける (オーディオスレッド)。</summary>
    void HandleMidi(Lv2Plugin plugin, MidiBuffer source, in MidiMessage m, int offset)
    {
        if (!m.IsChannelMessage)
        {
            Send(plugin, source, m, 0, offset);
            return;
        }
        if (m.Command == 0xB0)
        {
            if (Control.Learn.Capture(m.Channel, m.Data1)) return;
            var handle = Control.Learn.Lookup(m.Channel, m.Data1);
            if (handle >= 0)
            {
                var param = Volatile.Read(ref _learnParams)[handle];
                plugin.EnqueueParameter(offset, param, param.Denormalize(m.Data2 / 127.0));
                return;
            }
        }

        var decision = Control.Router.Handle(m, this);
        switch (decision.Action)
        {
            case ProgramAction.NotHandled:
                Send(plugin, source, m, 0, offset);
                break;
            case ProgramAction.Forward when m.Command == 0xB0:
                Control.Router.ReportBankForwarded(m.Channel, false);
                Send(plugin, source, m, 0, offset);
                break;
            case ProgramAction.Forward:
                if (decision.AllNotesOff) AllNotesOff(plugin, m.Channel, offset);
                Send(plugin, source, m, 0, offset);
                break;
            case ProgramAction.SetProgram or ProgramAction.SetParameter or ProgramAction.LoadMapEntry:
                // プリセットや状態の読み込みは、オーディオスレッドの外で行う (SetParameter は LV2 にはないので、SetProgram と同じく扱う)
                if (decision.AllNotesOff) AllNotesOff(plugin, m.Channel, offset);
                Control.Post(decision);
                break;
        }
    }

    void Send(Lv2Plugin plugin, MidiBuffer source, in MidiMessage m, int port, int offset)
    {
        if (!_acceptsMidi) return;
        if (m.IsSysEx) plugin.EnqueueMidi(port, offset, source.GetSysEx(m));
        // MIDI クロックとアクティブセンシングは、細かく連続して来るだけで、プラグインには要らない
        else if (m.Status is not (0xF8 or 0xFE)) plugin.EnqueueMidi(port, offset, m.Status, m.Data1, m.Data2);
    }

    /// <summary>そのチャンネルの音を止める (CC64 サステインの解除と CC123 All Notes Off)。</summary>
    void AllNotesOff(Lv2Plugin plugin, int channel, int offset)
    {
        if (!_acceptsMidi) return;
        plugin.EnqueueMidi(0, offset, (byte)(0xB0 | channel), 64, 0);
        plugin.EnqueueMidi(0, offset, (byte)(0xB0 | channel), 123, 0);
    }

    /// <summary>オーディオスレッドの外で行う作業 (画面スレッドで、オーディオの処理を止めた状態で呼ばれる)。</summary>
    void ExecuteDecision(ProgramDecision decision)
    {
        if (_plugin is not { } plugin) return;
        switch (decision.Action)
        {
            case ProgramAction.SetProgram or ProgramAction.SetParameter:
                SelectProgramAt(plugin, decision.Index);
                break;
            case ProgramAction.LoadMapEntry when decision.Entry is { } entry:
                if (entry.State is { Length: > 0 } state) plugin.LoadState(Convert.FromBase64String(state));
                else if (entry.File is { Length: > 0 } file) plugin.LoadState(ReadPresetFile(file));
                break;
        }
    }

    // ---- 状態とプリセット ----

    /// <summary>状態の書き出しで、オーディオの処理が終わるのを待つ長さ。</summary>
    static readonly TimeSpan s_stateTimeout = TimeSpan.FromSeconds(1);

    byte[] SaveStateCore(Lv2Plugin plugin)
    {
        // 画面で変えたばかりの値が、まだプラグインに渡っていないことがある
        if (plugin.HasPendingMessages) plugin.RunIdle();
        return plugin.SaveState();
    }

    /// <summary>状態を書き出す。オーディオの処理を止めてから呼ぶ。処理が終わらない・プラグインが断ったときは、null を返す。</summary>
    public byte[]? SaveState()
    {
        if (_plugin is not { } plugin) return null;
        try
        {
            if (Control.TryRunSuspended(() => SaveStateCore(plugin), s_stateTimeout, out var state)) return state;
            AppLog.Warning("プラグイン", $"「{Name}」の処理が終わらないため、状態を書き出しませんでした (前の状態を使います)");
        }
        catch (InvalidOperationException ex)
        {
            AppLog.Warning("プラグイン", $"「{Name}」の状態を書き出せませんでした (前の状態を使います): {ex.Message}");
        }
        return null;
    }

    public void CaptureState(JsonObject settings)
    {
        var layout = _plugin is { } plugin
            ? new PortLayout(Math.Min(plugin.AudioInputs.Count, MaxPortsPerDirection), Math.Min(plugin.AudioOutputs.Count, MaxPortsPerDirection),
                plugin.MidiInputs.Count > 0, plugin.MidiOutputs.Count > 0, plugin.Info.IsInstrument)
            : _cached;
        settings["path"] = _path;
        settings["classId"] = _uri;
        settings["name"] = Name;
        settings["audioIn"] = layout.AudioIn;
        settings["audioOut"] = layout.AudioOut;
        settings["midiIn"] = layout.MidiIn;
        settings["midiOut"] = layout.MidiOut;
        settings["instrument"] = layout.Instrument;
        PortCache.Write(settings, Ports);
        // 読み込めなかったとき・書き出せなかったときは、前に保存されていた状態をそのまま残す
        if (SaveState() is { } state) settings["state"] = Convert.ToBase64String(state);
    }

    Lv2Plugin Plugin => _plugin ?? throw new InvalidOperationException("プラグインを読み込めていません");

    // プリセットのファイル: 印 "TLVP"、版 (1)、プラグインの URI の長さと UTF-8、状態のバイト列。
    // LV2 のプリセットはバンドル (フォルダ) なので、1 つのファイルで扱えるよう、CLAP と同じ独自の形式にしている
    static ReadOnlySpan<byte> PresetMagic => "TLVP"u8;
    const int PresetVersion = 1;

    public void SavePreset(string path)
    {
        var plugin = Plugin;
        if (!Control.TryRunSuspended(() => SaveStateCore(plugin), s_stateTimeout, out var state) || state == null)
            throw new InvalidOperationException("プラグインの処理が終わらないか、状態を書き出せないため、プリセットを保存できませんでした");
        var uri = Encoding.UTF8.GetBytes(_uri);
        using var stream = File.Create(path);
        using var writer = new BinaryWriter(stream);
        writer.Write(PresetMagic);
        writer.Write(PresetVersion);
        writer.Write(uri.Length);
        writer.Write(uri);
        writer.Write(state);
    }

    public void LoadPreset(string path)
    {
        var plugin = Plugin;
        var state = ReadPresetFile(path);
        Control.RunSuspendedOrThrow(() => plugin.LoadState(state));
    }

    byte[] ReadPresetFile(string path)
    {
        var bytes = File.ReadAllBytes(path);
        if (bytes.Length < 12 || !bytes.AsSpan(0, 4).SequenceEqual(PresetMagic)) throw new InvalidDataException("LV2 のプリセットではありません");
        if (BitConverter.ToInt32(bytes, 4) != PresetVersion) throw new InvalidDataException("対応していない版のプリセットです");
        var length = BitConverter.ToInt32(bytes, 8);
        if (length < 0 || length > bytes.Length - 12) throw new InvalidDataException("プリセットが壊れています");
        if (Encoding.UTF8.GetString(bytes, 12, length) != _uri) throw new InvalidDataException("別のプラグインのプリセットです");
        return bytes[(12 + length)..];
    }

    // ---- エディタ ----

    public bool HasEditor => _plugin?.Info.Ui is { } ui && File.Exists(ui.BinaryPath);

    /// <summary>画面が ui:scaleFactor を受け取ると宣言しているときだけ、倍率を出す (ADLplug は宣言していない)。</summary>
    public bool CanSendEditorScale => _plugin?.Info.Ui is { SupportsScaleFactor: true };

    public IPluginEditor? CreateEditor()
    {
        if (_plugin is not { } plugin || _editor != null || !HasEditor) return null;
        return _editor = new Lv2Editor(plugin, PluginForUi, () => Control.RunSuspended(() => _plugin?.RunIdle()));
    }

    public void ReleaseEditor(IPluginEditor editor)
    {
        if (!ReferenceEquals(_editor, editor)) return;
        _editor = null;
        editor.Dispose();
    }

    public void Dispose()
    {
        _indexCancel?.Cancel();
        Unload();
    }
}
