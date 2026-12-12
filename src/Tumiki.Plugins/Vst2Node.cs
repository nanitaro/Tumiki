// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Text.Json.Nodes;
using Tumiki.Audio.Engine;
using Tumiki.Audio.Nodes;
using Tumiki.Core.Graph;
using Tumiki.Core.Logging;
using Tumiki.Plugins.Control;
using Tumiki.Plugins.Scanning;
using Tumiki.Vst2;
using Tumiki.Plugins.Resources;

namespace Tumiki.Plugins;

/// <summary>
/// VST2 プラグイン 1 つ分のノード (プロセス内で動かす 64bit 用)。
/// どのプラグインも MIDI 入力を持つ (MIDI を受け取れないプラグインでも、MIDI ラーンに使う)。
/// インストゥルメントはオーディオ出力、エフェクトはオーディオの入出力。MIDI を出せるプラグインは MIDI 出力も持つ。
/// VST2 は MIDI をそのまま受け取るので、サンプル位置も保たれる。プログラムチェンジは ProgramChangeRouter で振り分ける。
/// 読み込めなかった場合は、前回のポート構成を保ったまま無音のノードになる。
/// </summary>
public sealed class Vst2Node : ILatencyNode, IStatefulNode, IPluginNode, IConnectionAwareNode, IEngineStopAwareNode, IPanicAwareNode
{
    public const string TypeId = "plugin.vst2";

    const int MaxBlock = 8192;
    const int MaxChannels = 32;

    readonly string _path;
    readonly int _shellId;
    readonly PortLayout _cached;
    byte[]? _pendingState;
    Vst2Plugin? _plugin;
    Vst2Editor? _editor;
    float _sampleRate;
    int _latency;
    bool _acceptsMidi;
    // MIDI ラーンのハンドル (番号) → パラメータの番号
    int[] _learnParams = [];
    // ポートの番号 → プラグインのピン (入力・出力の 1 本) の番号。VST2 にはバスがないので、ピンを 2 本ずつ (メイン、補助 1 ...) のまとまりとみなす
    int[] _inputPins = [];
    int[] _outputPins = [];
    // ポートごとに、音を受け渡すか。メインのピンは常に、補助のピンは接続がつながっているときだけ。配列ごと差し替える
    bool[] _inputActive = [];
    bool[] _outputActive = [];
    // オーディオスレッドだけが使う: 受け渡しをやめた入力ピンのバッファを、無音にしたか
    bool[] _inputCleared = [];
    // 前回の保存で覚えたポート (読み込めなかったときも、名前と構成を保つ)
    readonly IReadOnlyList<PortInfo>? _cachedPorts;

    /// <summary>メインのまとまり (先頭の 2 ピン) より後ろは、補助とみなす。</summary>
    const int MainPins = 2;

    /// <summary>ポートの構成。読み込めなかったときのために、保存ファイルにも書いておく。</summary>
    sealed record PortLayout(int AudioIn, int AudioOut, bool MidiIn, bool MidiOut, bool Instrument);

    public Vst2Node(JsonObject settings)
    {
        _path = settings["path"]?.GetValue<string>() ?? "";
        _ = int.TryParse(settings["classId"]?.GetValue<string>(), out _shellId);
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
        var learnParams = new List<int>();
        Control.Learn.SetBindings(MidiLearnMap.Read(settings), key =>
        {
            if (_plugin == null || !int.TryParse(key, out var index) || index < 0 || index >= _plugin.NumParams) return -1;
            learnParams.Add(index);
            return learnParams.Count - 1;
        });
        Volatile.Write(ref _learnParams, learnParams.ToArray());
    }

    public bool TryApplySettings(JsonObject settings)
    {
        // 「別プロセスで動かす」を選んだら、作り直してブリッジのノードにする
        if (BridgedPluginNode.IsBridgeRequested(settings)) return false;
        // 同じプラグインのままなら、作り直さずに制御の設定だけ反映する
        if (settings["path"]?.GetValue<string>() != _path || settings["classId"]?.GetValue<string>() != _shellId.ToString()) return false;
        ApplyControlSettings(settings);
        return true;
    }

    // ---- IProgramTarget ----

    public bool HasProgramParameter(int channel) => false;

    public int ProgramCount(int channel) => _plugin?.NumPrograms ?? 0;

    /// <summary>
    /// 名前の表 (GetProgramNames) があればそこから、なければ今のプログラムの名前だけを返す
    /// (ほかの名前を取るにはプログラムを切り替える必要があるため)。
    /// </summary>
    public string? ProgramName(int channel, int index)
    {
        if (_programNames is { } cached && ReferenceEquals(cached.Plugin, _plugin) && index >= 0 && index < cached.Names.Length) return cached.Names[index];
        return _plugin is { } p && p.NumPrograms > 1 && index == p.CurrentProgram ? p.CurrentProgramName : null;
    }

    (Vst2Plugin Plugin, string[] Names)? _programNames;

    /// <summary>
    /// 全プログラムの名前。プラグインごとに 1 回だけ作って持つ。effGetProgramNameIndexed に対応していなければ、
    /// プログラムを順に切り替えて読む (音を止めた状態で行い、最後に元のプログラムへ戻す)。
    /// </summary>
    public IReadOnlyList<string> GetProgramNames()
    {
        if (_plugin is not { NumPrograms: > 1 } plugin) return [];
        if (_programNames is { } cached && ReferenceEquals(cached.Plugin, plugin)) return cached.Names;

        var count = plugin.NumPrograms;
        var names = new string[count];
        var indexed = true;
        for (int i = 0; i < count && indexed; i++)
        {
            var name = plugin.GetProgramNameIndexed(i);
            if (name == null) indexed = false;
            else names[i] = name;
        }
        if (!indexed)
        {
            try
            {
                Control.RunSuspendedOrThrow(() =>
                {
                    var original = plugin.CurrentProgram;
                    for (int i = 0; i < count; i++) names[i] = plugin.GetProgramName(i);
                    plugin.SetProgram(original);
                });
            }
            catch
            {
                return []; // 止められなかった (処理中など)。次に呼ばれたときに、もう一度試す
            }
        }
        for (int i = 0; i < count; i++)
            if (string.IsNullOrWhiteSpace(names[i])) names[i] = string.Format(Strings.Plugin_ProgramFallbackName, i + 1);
        _programNames = (plugin, names);
        return names;
    }

    public void SelectProgram(int index)
    {
        if (_plugin is not { } plugin || index < 0 || index >= plugin.NumPrograms) return;
        Control.RunSuspendedOrThrow(() => plugin.SetProgram(index));
    }

    public int CurrentProgram(int channel) => _plugin is { NumPrograms: > 0 } p ? p.CurrentProgram : -1;

    public string ProgramSource(int channel)
    {
        var count = _plugin?.NumPrograms ?? 0;
        return Control.Router.Settings.Mode switch
        {
            ProgramChangeMode.SetProgram or ProgramChangeMode.Parameter => string.Format(Strings.Plugin_SourceEffSetProgram, count),
            ProgramChangeMode.Map => Strings.Plugin_SourceMap,
            ProgramChangeMode.Ignore => Strings.Plugin_SourceIgnore,
            _ => _acceptsMidi ? string.Format(Strings.Plugin_SourcePassVst2, count) : Strings.Plugin_SourceNoMidi,
        };
    }

    /// <summary>状態の書き出しで、オーディオの処理が終わるのを待つ長さ。</summary>
    static readonly TimeSpan s_stateTimeout = TimeSpan.FromSeconds(1);

    /// <summary>
    /// 状態を書き出す。effGetChunk は、VST3 の getState と同じく、オーディオの処理を止めてから呼ぶ (<see cref="PluginControl.TryRunSuspended"/>)。
    /// 処理が終わらなければ、書き出さずに null を返す。
    /// </summary>
    public byte[]? SaveState()
    {
        if (_plugin is not { } plugin) return null;
        if (Control.TryRunSuspended(plugin.SaveState, s_stateTimeout, out var state)) return state;
        AppLog.Warning("プラグイン", $"「{Name}」の処理が終わらないため、状態を書き出しませんでした (前の状態を使います)");
        return null;
    }

    public IReadOnlyList<PluginParameterInfo> GetParameters()
    {
        var plugin = _plugin;
        if (plugin == null) return [];
        return Enumerable.Range(0, plugin.NumParams).Select(i => new PluginParameterInfo(i.ToString(), plugin.GetParameterName(i))).ToList();
    }

    public IReadOnlyList<ParameterValue> GetParameterValues()
    {
        var plugin = _plugin;
        if (plugin == null) return [];
        return Enumerable.Range(0, plugin.NumParams).Select(i =>
        {
            var display = $"{plugin.GetParameterDisplay(i)} {plugin.GetParameterLabel(i)}".Trim();
            return new ParameterValue(i.ToString(), plugin.GetParameterName(i), plugin.GetParameter(i), display, 0);
        }).ToList();
    }

    public void SetParameterValue(string key, double value)
    {
        if (_plugin is { } plugin && int.TryParse(key, out var index) && index >= 0 && index < plugin.NumParams)
            plugin.SetParameter(index, (float)value);
    }

    public string Name { get; }

    public string FilePath => _path;

    public string Format => "VST2";

    public string? Error { get; private set; }

    public string? StateWarning { get; private set; }

    public bool IsLoaded => _plugin != null;

    public bool IsInstrument => _plugin != null ? Layout().Instrument : _cached.Instrument;

    public bool SupportsBypass => !IsInstrument;

    public IReadOnlyList<PortInfo> Ports { get; }

    public int LatencySamples => Volatile.Read(ref _latency);

    public event EventHandler? LatencyChanged;

    /// <summary>VST2 のプラグインは、サンプルレートが変わっても作り直さないので、通知することはない。</summary>
    public event EventHandler? Reloaded { add { } remove { } }

    public string PresetFilter => $"{Strings.Plugin_Vst2PresetFilter}|*.fxp;*.fxb|{Strings.Plugin_Vst2ProgramFilter}|*.fxp|{Strings.Plugin_Vst2BankFilter}|*.fxb";

    public string PresetExtension => ".fxp";

    // ---- 読み込み ----

    PortLayout Layout()
    {
        var traits = _plugin!.GetTraits();
        // インストゥルメントのメインの入力は使わない (音は MIDI で鳴らす)。補助の入力は出す (VST3 と同じ扱い)
        var inputs = traits.IsInstrument ? Math.Max(0, Math.Min(traits.AudioInputs, MaxChannels + MainPins) - MainPins) : Math.Min(traits.AudioInputs, MaxChannels);
        return new PortLayout(
            inputs,
            Math.Min(traits.AudioOutputs, MaxChannels),
            traits.AcceptsMidi,
            traits.SendsMidi,
            traits.IsInstrument);
    }

    void Load()
    {
        Error = null;
        try
        {
            var bitness = PeInfo.GetBitness(_path);
            if (!File.Exists(_path)) throw new FileNotFoundException($"プラグインが見つかりません: {_path}");
            if (bitness != (Environment.Is64BitProcess ? 64 : 32))
                throw new NotSupportedException(bitness == 32
                    ? Strings.Plugin_32BitNotSupported
                    : Strings.Plugin_WrongArchitecture);

            var plugin = Vst2Plugin.Load(_path, _shellId);
            try
            {
                if (plugin.GetTraits().IsOffline) throw new NotSupportedException("オフライン処理用のプラグインは使えません");
                plugin.Setup(_sampleRate, MaxBlock);
                plugin.Resume();
                if (_pendingState != null)
                {
                    try { plugin.LoadState(_pendingState); }
                    catch (Exception ex) { StateWarning = string.Format(Strings.Plugin_StateRestoreFailed, ex.Message); }
                }
                _plugin = plugin;
                _acceptsMidi = plugin.GetTraits().AcceptsMidi;
                Volatile.Write(ref _latency, Math.Max(0, plugin.InitialDelay));
                plugin.IoModified += OnIoModified;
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

    void OnIoModified(object? sender, EventArgs e)
    {
        if (_plugin is not { } plugin) return;
        Volatile.Write(ref _latency, Math.Max(0, plugin.InitialDelay));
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

        var layout = Layout();
        var firstInputPin = layout.Instrument ? MainPins : 0;
        _inputPins = [.. Enumerable.Range(firstInputPin, layout.AudioIn)];
        _outputPins = [.. Enumerable.Range(0, layout.AudioOut)];
        var ports = new List<PortInfo> { PortInfo.MidiIn("midi", "MIDI") };
        // ピンが 3 本以上あるときは、プラグインが答えたラベル (「Main L」「Aux 1 L」など) を名前にする。2 本以下は、番号のまま
        ports.AddRange(_inputPins.Select(pin => PortInfo.AudioIn($"in{pin + 1}", PinName(plugin, true, pin, plugin.NumInputs))));
        if (layout.MidiOut) ports.Add(PortInfo.MidiOut("midiout", "MIDI"));
        ports.AddRange(_outputPins.Select(pin => PortInfo.AudioOut($"out{pin + 1}", PinName(plugin, false, pin, plugin.NumOutputs))));

        // つながりがわかるまでは、メインのピンだけを受け渡す
        _inputActive = [.. _inputPins.Select(pin => pin < MainPins)];
        _outputActive = [.. _outputPins.Select(pin => pin < MainPins)];
        _inputCleared = new bool[_inputPins.Length];
        return ports;
    }

    static string PinName(Vst2Plugin plugin, bool input, int pin, int pinCount)
    {
        if (pinCount > MainPins && plugin.GetPinProperties(input, pin) is { Label.Length: > 0 } info) return info.Label;
        return $"{pin + 1}";
    }

    /// <summary>
    /// どのポートに接続がつながっているかに合わせて、補助のピンの音を受け渡すかを決める (メインのピンは常に受け渡す)。
    /// つながっていない補助の入力は無音にし、つながっていない補助の出力は読み出さない。VST2 にはバスの有効・無効がないので、
    /// ホスト側で受け渡しをやめるだけで、プラグインには何も知らせない (配置を変える要求は、プラグインを不安定にすることがあるため)。
    /// </summary>
    public void OnConnectionsChanged(IReadOnlySet<string> connectedInputPorts, IReadOnlySet<string> connectedOutputPorts)
    {
        Volatile.Write(ref _inputActive, [.. _inputPins.Select(pin => pin < MainPins || connectedInputPorts.Contains($"in{pin + 1}"))]);
        Volatile.Write(ref _outputActive, [.. _outputPins.Select(pin => pin < MainPins || connectedOutputPorts.Contains($"out{pin + 1}"))]);
    }

    // ---- エンジンから ----

    public void Prepare(EngineFormat format)
    {
        var plugin = _plugin;
        if (plugin == null || Math.Abs(format.SampleRate - _sampleRate) < 0.5f) return;
        // VST2 は、止めてからサンプルレートを設定し直せばよい (作り直さなくてよい)
        plugin.Suspend();
        _sampleRate = format.SampleRate;
        plugin.Setup(_sampleRate, MaxBlock);
        plugin.Resume();
    }

    /// <summary>
    /// エンジンが止まった。プラグインを止めて動かし直し (effMainsChanged)、鳴っていた声と残響を消す。
    /// それで声を消さないプラグインのために、全チャンネルへ、サステインの解除・オールサウンドオフ・オールノートオフも送る (次のブロックで渡る)。
    /// </summary>
    public void OnEngineStopped() => Silence();

    /// <summary>パニック: エンジンが止まったときと同じく、プラグインを動かし直して、全チャンネルに音を止める CC を送る。</summary>
    public void Panic() => Silence();

    void Silence()
    {
        if (_plugin is not { } plugin) return;
        Control.RunSuspended(() =>
        {
            if (plugin.IsResumed)
            {
                plugin.Suspend();
                plugin.Resume();
            }
            if (!_acceptsMidi) return;
            for (int channel = 0; channel < 16; channel++)
            {
                AllNotesOff(plugin, channel, 0);
                plugin.EnqueueMidi(0, (byte)(0xB0 | channel), 120, 0);
            }
        });
    }

    public void Process(ProcessContext context)
    {
        var plugin = Volatile.Read(ref _plugin);
        if (plugin == null) return;
        // 状態の読み込み中やプログラムの切り替え中は処理しない (無音)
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

    void ProcessCore(Vst2Plugin plugin, ProcessContext context)
    {
        var midiIn = context.MidiInputs.Length > 0 ? context.MidiInputs[0] : null;
        var midiOut = context.MidiOutputs.Length > 0 ? context.MidiOutputs[0] : null;
        int inputs = Math.Max(0, plugin.NumInputs), outputs = Math.Max(0, plugin.NumOutputs);
        var inputPins = _inputPins;
        var outputPins = _outputPins;
        var inputActive = Volatile.Read(ref _inputActive);
        var outputActive = Volatile.Read(ref _outputActive);

        for (int offset = 0; offset < context.Frames; offset += MaxBlock)
        {
            var frames = Math.Min(MaxBlock, context.Frames - offset);

            for (int i = 0; i < inputPins.Length && i < context.AudioInputs.Length; i++)
            {
                var pin = inputPins[i];
                if (pin >= inputs) continue;
                if (inputActive[i])
                {
                    context.AudioInputs[i].AsSpan(offset, frames).CopyTo(plugin.GetInputBuffer(pin));
                    _inputCleared[i] = false;
                }
                else if (!_inputCleared[i])
                {
                    // つながりが外れた補助の入力は、前の音が残らないよう、一度だけ無音にする
                    plugin.GetInputBuffer(pin).Clear();
                    _inputCleared[i] = true;
                }
            }

            if (midiIn != null)
            {
                foreach (ref readonly var m in midiIn.Messages)
                {
                    if (m.Offset >= offset && m.Offset < offset + frames) HandleMidi(plugin, midiIn, m, m.Offset - offset);
                }
            }

            var time = context.Transport.Advanced(offset, context.SampleRate);
            plugin.SetTransport(time.Tempo, time.IsPlaying, time.TimeSigNumerator, time.TimeSigDenominator, time.PositionSamples, time.PositionPpq);
            plugin.Process(frames);

            for (int i = 0; i < outputPins.Length && i < context.AudioOutputs.Length; i++)
            {
                var pin = outputPins[i];
                if (pin < outputs && outputActive[i]) plugin.GetOutputBuffer(pin).Slice(0, frames).CopyTo(context.AudioOutputs[i].AsSpan(offset, frames));
            }

            if (midiOut != null)
            {
                foreach (ref readonly var m in plugin.MidiOut)
                    midiOut.Add(new MidiMessage(offset + Math.Clamp(m.Offset, 0, frames - 1), m.Status, m.Data1, m.Data2));
            }
        }
    }

    /// <summary>MIDI メッセージを、MIDI ラーン → プログラムチェンジのルーター → プラグイン、の順に振り分ける (オーディオスレッド)。</summary>
    void HandleMidi(Vst2Plugin plugin, MidiBuffer source, in MidiMessage m, int offset)
    {
        // SysEx (GM / GS / XG のリセットなど) は、本体ごと、そのまま渡す
        if (m.IsSysEx)
        {
            if (_acceptsMidi) plugin.EnqueueSysEx(offset, source.GetSysEx(m));
            return;
        }
        // MIDI クロックとアクティブセンシングは、細かく連続して来るだけで、プラグインには要らない (多くのホストも渡さない)
        if (m.Status is 0xF8 or 0xFE) return;

        if (m.Command == 0xB0)
        {
            if (Control.Learn.Capture(m.Channel, m.Data1)) return;
            var handle = Control.Learn.Lookup(m.Channel, m.Data1);
            if (handle >= 0)
            {
                plugin.SetParameter(Volatile.Read(ref _learnParams)[handle], m.Data2 / 127f);
                return;
            }
        }

        var decision = Control.Router.Handle(m, this);
        switch (decision.Action)
        {
            case ProgramAction.NotHandled:
                Send(plugin, m, offset);
                break;
            case ProgramAction.Forward when m.Command == 0xB0:
                // バンクセレクトは MIDI のまま渡す。プラグインが使うかどうかはわからないので、番号の計算では「受け付けていない」とみなす
                Control.Router.ReportBankForwarded(m.Channel, false);
                Send(plugin, m, offset);
                break;
            case ProgramAction.Forward:
                if (decision.AllNotesOff) AllNotesOff(plugin, m.Channel, offset);
                Send(plugin, m, offset);
                break;
            case ProgramAction.SetProgram or ProgramAction.SetParameter or ProgramAction.LoadMapEntry:
                // effSetProgram や状態の読み込みは、オーディオスレッドの外で行う
                if (decision.AllNotesOff) AllNotesOff(plugin, m.Channel, offset);
                Control.Post(decision);
                break;
        }
    }

    void Send(Vst2Plugin plugin, in MidiMessage m, int offset)
    {
        if (_acceptsMidi) plugin.EnqueueMidi(offset, m.Status, (byte)(m.Data1 & 0x7F), (byte)(m.Data2 & 0x7F));
    }

    /// <summary>そのチャンネルの音を止める (CC123 All Notes Off と CC64 サステインの解除)。</summary>
    void AllNotesOff(Vst2Plugin plugin, int channel, int offset)
    {
        if (!_acceptsMidi) return;
        plugin.EnqueueMidi(offset, (byte)(0xB0 | channel), 64, 0);
        plugin.EnqueueMidi(offset, (byte)(0xB0 | channel), 123, 0);
    }

    /// <summary>オーディオスレッドの外で行う作業 (画面スレッドで、オーディオの処理を止めた状態で呼ばれる)。</summary>
    void ExecuteDecision(ProgramDecision decision)
    {
        if (_plugin is not { } plugin) return;
        switch (decision.Action)
        {
            case ProgramAction.SetProgram or ProgramAction.SetParameter:
                if (decision.Index >= 0 && decision.Index < plugin.NumPrograms) plugin.SetProgram(decision.Index);
                break;
            case ProgramAction.LoadMapEntry when decision.Entry is { } entry:
                if (entry.State is { Length: > 0 } state) plugin.LoadState(Convert.FromBase64String(state));
                else if (entry.File is { Length: > 0 } file) LoadPresetCore(plugin, file);
                break;
        }
    }

    // ---- 状態とプリセット ----

    public void CaptureState(JsonObject settings)
    {
        var layout = _plugin != null ? Layout() : _cached;
        settings["path"] = _path;
        settings["classId"] = _shellId.ToString();
        settings["name"] = Name;
        settings["audioIn"] = layout.AudioIn;
        settings["audioOut"] = layout.AudioOut;
        settings["midiIn"] = layout.MidiIn;
        settings["midiOut"] = layout.MidiOut;
        settings["instrument"] = layout.Instrument;
        PortCache.Write(settings, Ports);
        // 読み込めなかったときは、前に保存されていた状態をそのまま残す
        // 処理が止まらず書き出せなかったときも、前の状態を残す
        if (SaveState() is { } state) settings["state"] = Convert.ToBase64String(state);
    }

    Vst2Plugin Plugin => _plugin ?? throw new InvalidOperationException("プラグインを読み込めていません");

    public void SavePreset(string path)
    {
        var plugin = Plugin;
        var bank = string.Equals(System.IO.Path.GetExtension(path), ".fxb", StringComparison.OrdinalIgnoreCase);
        // 中で effGetChunk を呼ぶので、処理を止める
        if (!Control.TryRunSuspended(() => bank ? plugin.SaveBankFile() : plugin.SaveProgramFile(), s_stateTimeout, out var bytes) || bytes == null)
            throw new InvalidOperationException("プラグインの処理が終わらないため、プリセットを保存できませんでした");
        File.WriteAllBytes(path, bytes);
    }

    public void LoadPreset(string path)
    {
        var plugin = Plugin;
        Control.RunSuspendedOrThrow(() => LoadPresetCore(plugin, path));
    }

    static void LoadPresetCore(Vst2Plugin plugin, string path)
    {
        var bytes = File.ReadAllBytes(path);
        if (FxFile.IsBank(bytes)) plugin.LoadBankFile(bytes);
        else plugin.LoadProgramFile(bytes);
    }

    // ---- エディタ ----

    public bool HasEditor => _plugin?.HasEditor ?? false;

    public IPluginEditor? CreateEditor()
    {
        if (_plugin is not { HasEditor: true } plugin || _editor != null) return null;
        _editor = new Vst2Editor(plugin);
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

        var plugin = Interlocked.Exchange(ref _plugin, null);
        if (plugin != null)
        {
            plugin.IoModified -= OnIoModified;
            plugin.Dispose();
        }
    }
}
