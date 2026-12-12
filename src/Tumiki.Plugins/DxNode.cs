// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Text;
using System.Text.Json.Nodes;
using Tumiki.Audio.Engine;
using Tumiki.Audio.Nodes;
using Tumiki.Core.Graph;
using Tumiki.Core.Logging;
using Tumiki.Dx;
using Tumiki.Plugins.Control;
using Tumiki.Plugins.Scanning;
using Tumiki.Plugins.Resources;

namespace Tumiki.Plugins;

/// <summary>
/// DirectX プラグイン (DX / DXi) 1 つ分のノード (プロセス内で動かす)。ひな形は ClapNode。
/// DX はステレオ (またはモノラル) のエフェクト、DXi は MIDI で鳴る音源で、出力ピンごとにステレオの出力を出す。
/// どのプラグインも MIDI 入力を持つ (MIDI ラーンに使う。MFX を持つプラグインには、MIDI もそのまま渡す)。
/// 音源かどうかは、登録 (HKCR\MfxSoftSynths) で決め、スキャンが設定の instrument に入れる
/// (テンポを知るために MFX を持つエフェクトがあるので、MFX の有無では決めない)。
/// DX にはプログラムがないので、プログラムチェンジは MIDI のまま渡すか、プログラムマップ (状態の切り替え) か、無視する。
/// 読み込めなかった場合は、前回のポート構成を保ったまま無音のノードになる。
/// </summary>
public sealed class DxNode : IStatefulNode, IPluginNode, IEngineStopAwareNode, IPanicAwareNode
{
    public const string TypeId = "plugin.dx";

    readonly string _path;
    readonly string _classId;
    readonly bool _instrument;
    readonly PortLayout _cached;
    readonly IReadOnlyList<PortInfo>? _cachedPorts;
    readonly byte[]? _pendingState;
    DxPlugin? _plugin;
    DxEditor? _editor;
    int _sampleRate;
    int _audioIn;
    int _audioOut;
    // MIDI ラーンのハンドル (番号) → パラメータの番号
    int[] _learnParams = [];

    /// <summary>ポートの構成。読み込めなかったときのために、保存ファイルにも書いておく (キーは VST2 / VST3 / CLAP と同じ)。</summary>
    sealed record PortLayout(int AudioIn, int AudioOut, bool Instrument);

    public DxNode(JsonObject settings)
    {
        _path = settings["path"]?.GetValue<string>() ?? "";
        _classId = settings["classId"]?.GetValue<string>() ?? "";
        _instrument = settings["instrument"]?.GetValue<bool>() ?? false;
        Name = settings["name"]?.GetValue<string>() ?? System.IO.Path.GetFileNameWithoutExtension(_path);
        _cachedPorts = PortCache.Read(settings);
        _cached = new PortLayout(
            NodeSettings.GetInt(settings, "audioIn", _instrument ? 0 : 2),
            NodeSettings.GetInt(settings, "audioOut", 2),
            _instrument);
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
            if (FindParam(key) is not { } param) return -1;
            learnParams.Add(param.Index);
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

    // ---- IProgramTarget (DX にはプログラムがない) ----

    public bool HasProgramParameter(int channel) => false;

    public int ProgramCount(int channel) => 0;

    public string? ProgramName(int channel, int index) => null;

    public IReadOnlyList<string> GetProgramNames() => [];

    public void SelectProgram(int index)
    {
    }

    public int CurrentProgram(int channel) => -1;

    public string ProgramSource(int channel) => Control.Router.Settings.Mode switch
    {
        ProgramChangeMode.Map => Strings.Plugin_SourceMap,
        ProgramChangeMode.Ignore => Strings.Plugin_SourceIgnore,
        ProgramChangeMode.Parameter or ProgramChangeMode.SetProgram => Strings.Plugin_SourceDxNoPrograms,
        _ => _plugin?.HasMfx == true ? Strings.Plugin_SourcePass : Strings.Plugin_SourceNoMidi,
    };

    // ---- パラメータ (IMediaParamInfo を持つプラグインだけ) ----

    DxParameterInfo? FindParam(string key)
    {
        if (_plugin is not { } plugin || !int.TryParse(key, out var index)) return null;
        foreach (var p in plugin.Parameters)
            if (p.Index == index) return p;
        return null;
    }

    public IReadOnlyList<PluginParameterInfo> GetParameters() =>
        _plugin is { } plugin ? [.. plugin.Parameters.Select(p => new PluginParameterInfo(p.Index.ToString(), p.Name))] : [];

    public IReadOnlyList<ParameterValue> GetParameterValues()
    {
        if (_plugin is not { } plugin) return [];
        var list = new List<ParameterValue>();
        foreach (var p in plugin.Parameters)
        {
            var value = plugin.TryGetParameter(p.Index, out var v) ? v : p.Neutral;
            list.Add(new ParameterValue(p.Index.ToString(), p.Name, p.Normalize(value), p.Format(value), Steps(p)));
        }
        return list;
    }

    static int Steps(DxParameterInfo p) => p.Type switch
    {
        DxParameterType.Bool => 2,
        DxParameterType.Enum or DxParameterType.Int when p.Max > p.Min && p.Max - p.Min <= 1000 => (int)MathF.Round(p.Max - p.Min) + 1,
        _ => 0,
    };

    /// <summary>パラメータの値 (0〜1) を設定する (画面スレッドから)。IMediaParams の SetParam は、処理中に呼んでもよい (プラグインが自分で排他する)。</summary>
    public void SetParameterValue(string key, double value)
    {
        if (_plugin is not { } plugin || FindParam(key) is not { } param) return;
        plugin.SetParameter(param.Index, param.Denormalize(value));
    }

    public string Name { get; }

    public string FilePath => _path;

    public string Format => "DX";

    public string? Error { get; private set; }

    public string? StateWarning { get; private set; }

    public bool IsLoaded => _plugin != null;

    public bool IsInstrument => _instrument;

    public bool SupportsBypass => !IsInstrument;

    public IReadOnlyList<PortInfo> Ports { get; }

    public int LatencySamples => 0;

    /// <summary>DX のプラグインは、サンプルレートが変わっても作り直さない (つなぎ直すだけ) ので、通知することはない。</summary>
    public event EventHandler? Reloaded { add { } remove { } }

    public const string PresetFileExtension = ".tumikidx";

    public string PresetFilter => $"{string.Format(Strings.Plugin_DxStateFilter, PresetFileExtension)}|*{PresetFileExtension}";

    public string PresetExtension => PresetFileExtension;

    // ---- 読み込み ----

    void Load()
    {
        Error = null;
        try
        {
            if (!Guid.TryParse(_classId, out var clsid)) throw new InvalidOperationException($"CLSID が正しくありません: {_classId}");
            if (_path.Length > 0 && File.Exists(_path))
            {
                var bitness = PeInfo.GetBitness(_path);
                if (bitness != 0 && bitness != (Environment.Is64BitProcess ? 64 : 32))
                    throw new NotSupportedException("このプロセスでは読み込めない形式のプラグインです");
            }

            var plugin = new DxPlugin(_path, clsid);
            try
            {
                // 状態は、動かす前に読み込む
                if (_pendingState != null)
                {
                    try { plugin.LoadState(_pendingState); }
                    catch (Exception ex) { StateWarning = string.Format(Strings.Plugin_StateRestoreFailed, ex.Message); }
                }
                plugin.Activate(_sampleRate);
                _plugin = plugin;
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

    IReadOnlyList<PortInfo> BuildPorts()
    {
        if (_plugin is not { } plugin)
        {
            // 読み込めなかったときは、前回のポート (名前も) を保つ。なければ、覚えておいた数から作る
            if (_cachedPorts != null) return _cachedPorts;
            var cached = new List<PortInfo> { PortInfo.MidiIn("midi", "MIDI") };
            cached.AddRange(Enumerable.Range(0, _cached.AudioIn).Select(i => PortInfo.AudioIn($"in{i + 1}", $"{i + 1}")));
            cached.AddRange(Enumerable.Range(0, _cached.AudioOut).Select(i => PortInfo.AudioOut($"out{i + 1}", $"{i + 1}")));
            return cached;
        }

        var ports = new List<PortInfo> { PortInfo.MidiIn("midi", "MIDI") };
        // 音源は、入力のピンに無音を送るだけなので、音の入力を出さない
        _audioIn = _instrument ? 0 : plugin.InputChannels;
        for (var c = 0; c < _audioIn; c++) ports.Add(PortInfo.AudioIn($"in{c + 1}", $"{c + 1}"));
        // 出力は、ピンごとにステレオ。最初のピンは VST と同じ out1 / out2、ほかはピンの名前を付ける
        for (var p = 0; p < plugin.OutputPinNames.Count; p++)
        {
            for (var c = 0; c < 2; c++)
            {
                var main = p == 0;
                var pinName = plugin.OutputPinNames[p].Length > 0 ? plugin.OutputPinNames[p] : $"Out {p + 1}";
                ports.Add(PortInfo.AudioOut(main ? $"out{c + 1}" : $"out{p}_{c + 1}", main ? $"{c + 1}" : $"{pinName} {c + 1}"));
            }
        }
        _audioOut = plugin.OutputPinNames.Count * 2;
        return ports;
    }

    // ---- エンジンから ----

    public void Prepare(EngineFormat format)
    {
        if (_plugin is not { } plugin) return;
        var rate = format.SampleRate;
        if (rate == _sampleRate && plugin.IsRunning) return;
        // サンプルレートが変わったら、ピンをつなぎ直す (作り直さなくてよい)。止めたあとなら、動かし直す
        _sampleRate = rate;
        Control.RunSuspended(() => plugin.Activate(rate));
        if (Control.LastError is { } error) AppLog.Warning("プラグイン", $"「{Name}」を動かし直せませんでした: {error}");
    }

    /// <summary>
    /// エンジンが止まった。プラグインを止める (DXi は OnStop で鳴っている声を消す)。次の Prepare で動かし直す。
    /// </summary>
    public void OnEngineStopped()
    {
        if (_plugin is not { } plugin) return;
        Control.RunSuspended(plugin.Stop);
    }

    /// <summary>パニック: エンジンは動いたまま、全チャンネルに音を止める CC を送る (次のブロックで渡る)。</summary>
    public void Panic()
    {
        if (_plugin is not { } plugin || !plugin.HasMfx) return;
        Control.RunSuspended(() =>
        {
            for (var channel = 0; channel < 16; channel++)
            {
                plugin.QueueMidi(0, (byte)(0xB0 | channel), 64, 0);
                plugin.QueueMidi(0, (byte)(0xB0 | channel), 123, 0);
                plugin.QueueMidi(0, (byte)(0xB0 | channel), 120, 0);
            }
        });
    }

    public void Process(ProcessContext context)
    {
        var plugin = Volatile.Read(ref _plugin);
        if (plugin == null) return;
        // 状態の読み込みやつなぎ直しの間は処理しない (無音)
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

    void ProcessCore(DxPlugin plugin, ProcessContext context)
    {
        var inputs = Math.Min(_audioIn, context.AudioInputs.Length);
        var outputs = Math.Min(Math.Min(_audioOut, plugin.OutputBufferCount), context.AudioOutputs.Length);
        var midi = context.MidiInputs.Length > 0 ? context.MidiInputs[0] : null;

        for (var offset = 0; offset < context.Frames; offset += DxPlugin.MaxBlockFrames)
        {
            var frames = Math.Min(DxPlugin.MaxBlockFrames, context.Frames - offset);
            for (var c = 0; c < inputs; c++) context.AudioInputs[c].AsSpan(offset, frames).CopyTo(plugin.GetInputBuffer(c));

            if (midi != null)
            {
                foreach (ref readonly var m in midi.Messages)
                {
                    if (m.Offset < offset || m.Offset >= offset + frames) continue;
                    HandleMidi(plugin, midi, m, m.Offset - offset);
                }
            }

            var time = context.Transport.Advanced(offset, context.SampleRate);
            plugin.Process(frames, inputs, time.Tempo, time.TimeSigNumerator, time.TimeSigDenominator);
            for (var c = 0; c < outputs; c++) plugin.GetOutputBuffer(c)[..frames].CopyTo(context.AudioOutputs[c].AsSpan(offset, frames));
        }
    }

    /// <summary>MIDI を、MIDI ラーン → プログラムチェンジのルーター → プラグイン、の順に振り分ける (オーディオスレッド)。</summary>
    void HandleMidi(DxPlugin plugin, MidiBuffer source, in MidiMessage m, int offset)
    {
        // SysEx (GM / GS / XG のリセットなど) は、本体ごと、そのまま渡す (MFX では OnEvents で。ラーンもルーターも通さない)。
        // 使うかどうかは、DXi による (使わなければ、何も起きない)
        if (m.IsSysEx)
        {
            plugin.QueueSysEx(offset, source.GetSysEx(m));
            return;
        }
        // MIDI クロックとアクティブセンシングは、細かく連続して来るだけで、プラグインには要らない
        if (m.Status >= 0xF0) return;

        if (m.Command == 0xB0)
        {
            if (Control.Learn.Capture(m.Channel, m.Data1)) return;
            var handle = Control.Learn.Lookup(m.Channel, m.Data1);
            if (handle >= 0)
            {
                var index = Volatile.Read(ref _learnParams)[handle];
                if (FindParamByIndex(plugin, index) is { } param) plugin.SetParameter(index, param.Denormalize(m.Data2 / 127.0));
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
                Control.Router.ReportBankForwarded(m.Channel, false);
                Send(plugin, m, offset);
                break;
            case ProgramAction.Forward:
                if (decision.AllNotesOff) AllNotesOff(plugin, m.Channel, offset);
                Send(plugin, m, offset);
                break;
            case ProgramAction.LoadMapEntry:
                // 状態の読み込みは、オーディオスレッドの外で行う
                if (decision.AllNotesOff) AllNotesOff(plugin, m.Channel, offset);
                Control.Post(decision);
                break;
        }
    }

    static DxParameterInfo? FindParamByIndex(DxPlugin plugin, int index)
    {
        var list = plugin.Parameters;
        for (var i = 0; i < list.Count; i++)
            if (list[i].Index == index) return list[i];
        return null;
    }

    static void Send(DxPlugin plugin, in MidiMessage m, int offset) =>
        plugin.QueueMidi(offset, m.Status, (byte)(m.Data1 & 0x7F), (byte)(m.Data2 & 0x7F));

    /// <summary>そのチャンネルの音を止める (CC64 サステインの解除と CC123 All Notes Off)。</summary>
    static void AllNotesOff(DxPlugin plugin, int channel, int offset)
    {
        plugin.QueueMidi(offset, (byte)(0xB0 | channel), 64, 0);
        plugin.QueueMidi(offset, (byte)(0xB0 | channel), 123, 0);
    }

    /// <summary>オーディオスレッドの外で行う作業 (画面スレッドで、オーディオの処理を止めた状態で呼ばれる)。</summary>
    void ExecuteDecision(ProgramDecision decision)
    {
        if (_plugin is not { } plugin || decision.Action != ProgramAction.LoadMapEntry || decision.Entry is not { } entry) return;
        if (entry.State is { Length: > 0 } state) plugin.LoadState(Convert.FromBase64String(state));
        else if (entry.File is { Length: > 0 } file) plugin.LoadState(ReadPresetFile(plugin, file));
    }

    // ---- 状態とプリセット ----

    /// <summary>状態の書き出しで、オーディオの処理が終わるのを待つ長さ。</summary>
    static readonly TimeSpan s_stateTimeout = TimeSpan.FromSeconds(1);

    /// <summary>
    /// 状態を書き出す (IPersistStream)。ほかの形式と同じく、オーディオの処理を止めてから呼ぶ (<see cref="PluginControl.TryRunSuspended"/>)。
    /// 処理が終わらなければ、書き出さずに null を返す。
    /// </summary>
    public byte[]? SaveState()
    {
        if (_plugin is not { } plugin) return null;
        if (Control.TryRunSuspended(plugin.SaveState, s_stateTimeout, out var state)) return state;
        AppLog.Warning("プラグイン", $"「{Name}」の処理が終わらないため、状態を書き出しませんでした (前の状態を使います)");
        return null;
    }

    public void CaptureState(JsonObject settings)
    {
        settings["path"] = _path;
        settings["classId"] = _classId;
        settings["name"] = Name;
        settings["audioIn"] = _plugin != null ? _audioIn : _cached.AudioIn;
        settings["audioOut"] = _plugin != null ? _audioOut : _cached.AudioOut;
        settings["midiIn"] = true;
        settings["midiOut"] = false;
        settings["instrument"] = _instrument;
        PortCache.Write(settings, Ports);
        // 読み込めなかったとき・処理が止まらず書き出せなかったときは、前に保存されていた状態をそのまま残す
        if (SaveState() is { } state) settings["state"] = Convert.ToBase64String(state);
    }

    DxPlugin Plugin => _plugin ?? throw new InvalidOperationException("プラグインを読み込めていません");

    // プリセットのファイル: 印 "TDXP"、版 (1)、CLSID の長さと UTF-8、状態のバイト列。DX には決まったプリセットの形式がないため、独自の形式にしている
    static ReadOnlySpan<byte> PresetMagic => "TDXP"u8;
    const int PresetVersion = 1;

    public void SavePreset(string path)
    {
        var plugin = Plugin;
        if (!Control.TryRunSuspended(plugin.SaveState, s_stateTimeout, out var state) || state == null)
            throw new InvalidOperationException("プラグインの処理が終わらないか、状態を書き出せないため、プリセットを保存できませんでした");
        var id = Encoding.UTF8.GetBytes(plugin.ClassId.ToString("B").ToUpperInvariant());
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

    static byte[] ReadPresetFile(DxPlugin plugin, string path)
    {
        var bytes = File.ReadAllBytes(path);
        if (bytes.Length < 12 || !bytes.AsSpan(0, 4).SequenceEqual(PresetMagic)) throw new InvalidDataException("DirectX プラグインのプリセットではありません");
        if (BitConverter.ToInt32(bytes, 4) != PresetVersion) throw new InvalidDataException("対応していない版のプリセットです");
        var idLength = BitConverter.ToInt32(bytes, 8);
        if (idLength < 0 || 12 + idLength > bytes.Length) throw new InvalidDataException("プリセットが壊れています");
        var id = Encoding.UTF8.GetString(bytes, 12, idLength);
        if (!Guid.TryParse(id, out var clsid) || clsid != plugin.ClassId) throw new InvalidDataException("別のプラグインのプリセットです");
        return bytes[(12 + idLength)..];
    }

    // ---- エディタ (プロパティページ) ----

    public bool HasEditor => _plugin?.PageClassIds.Count > 0;

    public IPluginEditor? CreateEditor()
    {
        if (_plugin is not { } plugin || _editor != null || !HasEditor) return null;
        try
        {
            var page = plugin.CreatePropertyPage() ?? throw new InvalidOperationException("プロパティページを作れませんでした");
            _editor = new DxEditor(page);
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
        Interlocked.Exchange(ref _plugin, null)?.Dispose();
    }
}
