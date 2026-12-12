// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Tumiki.Clap.Interop;

namespace Tumiki.Clap;

/// <summary>プラグインから受け取った MIDI メッセージ (CLAP のノートは、ノートオン / オフに直したもの)。</summary>
public readonly record struct ClapMidiOut(int Offset, int Port, byte Status, byte Data1, byte Data2);

/// <summary>オーディオのポート (clap_audio_port_info)。</summary>
public sealed record ClapAudioPortDesc(uint Id, string Name, int Channels, bool IsMain);

/// <summary>ノート (MIDI) のポート (clap_note_port_info)。</summary>
public sealed record ClapNotePortDesc(uint Id, string Name, ClapNoteDialect Supported, ClapNoteDialect Preferred);

/// <summary>パラメータの情報 (clap_param_info)。値は、プラグインの単位 (Min〜Max) のまま。</summary>
public sealed record ClapParamDesc(uint Id, string Name, string Module, double Min, double Max, double Default, ClapParamFlags Flags)
{
    public bool IsStepped => Flags.HasFlag(ClapParamFlags.IsStepped);

    public bool IsHidden => Flags.HasFlag(ClapParamFlags.IsHidden);

    public bool IsReadOnly => Flags.HasFlag(ClapParamFlags.IsReadonly);

    /// <summary>0〜1 に直す。</summary>
    public double Normalize(double value) => Max > Min ? Math.Clamp((value - Min) / (Max - Min), 0, 1) : 0;

    /// <summary>0〜1 から、プラグインの単位に戻す (段階のあるものは、いちばん近い段に丸める)。</summary>
    public double Denormalize(double normalized)
    {
        var value = Min + Math.Clamp(normalized, 0, 1) * (Max - Min);
        return IsStepped ? Math.Round(value) : value;
    }

    /// <summary>段の数 (段階のないものは 0)。</summary>
    public int Steps => IsStepped && Max > Min ? (int)Math.Round(Max - Min) : 0;
}

/// <summary>
/// CLAP プラグイン 1 インスタンス。
/// スレッドの決まり (CLAP の main-thread / audio-thread):
///   - 作ったスレッドを main-thread とする (アプリでは画面スレッド)。Load、Activate、パラメータの情報、状態、エディタは、このスレッドから呼ぶ。
///   - Process を呼ぶスレッドを audio-thread とする。オーディオの処理を止めた状態で、main-thread から audio-thread の関数
///     (stop_processing、reset、動作中の flush) を呼ぶときは、その間だけ audio-thread として扱う (thread-check に答える)。
///   - プラグインからの「main-thread で呼んで」という頼み (request_callback など) は、オーディオスレッドからも来るので、
///     印を付けるだけにして、作業用のスレッドが画面スレッドへ渡す (オーディオスレッドでメモリを確保しない)。
///     画面スレッドがない (テストなど) ときは、<see cref="PumpMainThread"/> が呼ばれたときに処理する。
/// </summary>
public sealed unsafe partial class ClapPlugin : IDisposable
{
    const int PendingCallback = 1;
    const int PendingRestart = 2;
    const int PendingFlush = 4;

    /// <summary>画面から変えたパラメータを、オーディオスレッドへ渡す待ち行列の長さ。</summary>
    const int ParamQueueSize = 1024;

    [ThreadStatic] static bool t_audio;

    readonly ClapModule _module;
    readonly ClapNativeHost* _host;
    GCHandle _self;
    ClapNativePlugin* _plugin;
    readonly int _mainThreadId;
    readonly SynchronizationContext? _mainContext;

    // プラグインの拡張 (ないものは null)
    ClapPluginAudioPorts* _audioPortsExt;
    ClapPluginNotePorts* _notePortsExt;
    ClapPluginParams* _paramsExt;
    ClapPluginState* _stateExt;
    ClapPluginLatency* _latencyExt;
    ClapPluginGui* _guiExt;
    ClapPluginPresetLoad* _presetLoadExt;

    readonly ClapInputEventList _in = new();
    readonly ClapOutputEventList _out = new();
    readonly ClapProcess* _process;
    readonly ClapEventTransport* _transport;
    bool _transportSet;
    long _steadyTime;

    ClapAudioBuffer* _inputBuffers;
    ClapAudioBuffer* _outputBuffers;
    int _bufferFrames;

    ClapNoteDialect[] _noteInDialects = [];
    ClapNoteDialect[] _noteOutDialects = [];

    readonly ClapMidiOut[] _midiOut = new ClapMidiOut[ClapOutputEventList.MaxEvents];
    int _midiOutCount;

    // 画面 → オーディオスレッドのパラメータの待ち行列 (書くのは画面スレッドだけ、読むのは処理しているスレッドだけ)
    readonly uint[] _queuedIds = new uint[ParamQueueSize];
    readonly double[] _queuedValues = new double[ParamQueueSize];
    int _queueWrite;
    int _queueRead;

    ClapParamDesc[]? _params;
    long _lastProcessTicks = long.MinValue / 2;
    int _pending;
    int _posted;
    bool _disposed;

    public string Path { get; }

    public ClapDescriptorInfo Descriptor { get; }

    public double SampleRate { get; private set; } = 44100;

    public int MaxFrames { get; private set; } = 512;

    public bool IsActive { get; private set; }

    public bool IsProcessing { get; private set; }

    public IReadOnlyList<ClapAudioPortDesc> AudioInputs { get; private set; } = [];

    public IReadOnlyList<ClapAudioPortDesc> AudioOutputs { get; private set; } = [];

    public IReadOnlyList<ClapNotePortDesc> NoteInputs { get; private set; } = [];

    public IReadOnlyList<ClapNotePortDesc> NoteOutputs { get; private set; } = [];

    /// <summary>プラグインの遅延 (サンプル)。動かし始めたときと、動かし直したときに読み直す。</summary>
    public int LatencySamples { get; private set; }

    /// <summary>プラグインが、状態が変わったと知らせてきたか (mark_dirty)。読んだら false に戻す。</summary>
    public bool StateDirty { get; set; }

    /// <summary>プラグインが出したログ (main-thread から。オーディオスレッドで出たものは捨てる)。</summary>
    public Action<ClapLogSeverity, string>? Log { get; set; }

    /// <summary>プラグインが、止めて動かし直すよう求めてきた (遅延の変化など)。main-thread で呼ばれる。登録がなければ、自分で動かし直す。</summary>
    public event EventHandler? RestartRequested;

    /// <summary>処理していない間に、パラメータを渡すよう求めてきた。main-thread で呼ばれる。登録がなければ、自分で渡す。</summary>
    public event EventHandler? FlushRequested;

    /// <summary>動かし直したあと、遅延が変わった (main-thread)。</summary>
    public event EventHandler? LatencyChanged;

    /// <summary>エディタの大きさを変えるよう求めてきた (幅, 高さ。画面のピクセル。main-thread)。</summary>
    public event Action<int, int>? GuiResizeRequested;

    ClapPlugin(string path, ClapModule module, ClapDescriptorInfo descriptor)
    {
        Path = path;
        _module = module;
        Descriptor = descriptor;
        _mainThreadId = Environment.CurrentManagedThreadId;
        _mainContext = SynchronizationContext.Current;
        _self = GCHandle.Alloc(this);
        _host = (ClapNativeHost*)NativeMemory.AllocZeroed((nuint)sizeof(ClapNativeHost));
        HostCallbacks.Fill(_host, (void*)GCHandle.ToIntPtr(_self));
        _process = (ClapProcess*)NativeMemory.AllocZeroed((nuint)sizeof(ClapProcess));
        _transport = (ClapEventTransport*)NativeMemory.AllocZeroed((nuint)sizeof(ClapEventTransport));
    }

    /// <summary>
    /// プラグインを作る (main-thread になるスレッドから呼ぶ)。pluginId が空なら、ファイルの中の最初のプラグイン。
    /// 作っただけでは動かない (<see cref="Activate"/> を呼ぶ)。
    /// </summary>
    public static ClapPlugin Load(string path, string? pluginId = null)
    {
        var module = ClapModule.Acquire(path);
        ClapPlugin? plugin = null;
        try
        {
            var descriptors = module.GetDescriptors();
            var descriptor = string.IsNullOrEmpty(pluginId) ? descriptors.FirstOrDefault() : descriptors.FirstOrDefault(d => d.Id == pluginId);
            if (descriptor == null)
                throw new InvalidOperationException(string.IsNullOrEmpty(pluginId) ? $"CLAP のプラグインが入っていません: {path}" : $"CLAP のプラグイン「{pluginId}」が見つかりません: {path}");

            plugin = new ClapPlugin(path, module, descriptor);
            plugin.Create();
            return plugin;
        }
        catch
        {
            if (plugin != null) plugin.Dispose();
            else module.Dispose();
            throw;
        }
    }

    void Create()
    {
        var factory = _module.Factory;
        var id = Utf8.Allocate(Descriptor.Id);
        try
        {
            _plugin = factory->CreatePlugin(factory, _host, id);
        }
        finally
        {
            NativeMemory.Free(id);
        }
        if (_plugin == null) throw new InvalidOperationException($"CLAP のプラグインを作れませんでした: {Descriptor.Name}");
        MainThreadPump.Register(this);
        if (_plugin->Init(_plugin) == 0)
        {
            // init に失敗したものは、destroy だけ呼んでよい
            var failed = _plugin;
            _plugin = null;
            failed->Destroy(failed);
            throw new InvalidOperationException($"CLAP のプラグインを初期化できませんでした: {Descriptor.Name}");
        }

        _audioPortsExt = (ClapPluginAudioPorts*)GetExtension(ClapConstants.ExtAudioPorts);
        _notePortsExt = (ClapPluginNotePorts*)GetExtension(ClapConstants.ExtNotePorts);
        _paramsExt = (ClapPluginParams*)GetExtension(ClapConstants.ExtParams);
        _stateExt = (ClapPluginState*)GetExtension(ClapConstants.ExtState);
        _latencyExt = (ClapPluginLatency*)GetExtension(ClapConstants.ExtLatency);
        _guiExt = (ClapPluginGui*)GetExtension(ClapConstants.ExtGui);
        _presetLoadExt = (ClapPluginPresetLoad*)GetExtension(ClapConstants.ExtPresetLoad);
        if (_presetLoadExt == null) _presetLoadExt = (ClapPluginPresetLoad*)GetExtension(ClapConstants.ExtPresetLoadCompat);
        ReadPorts();
    }

    void* GetExtension(ReadOnlySpan<byte> id)
    {
        var plugin = Plugin;
        fixed (byte* p = Utf8.Terminated(id)) return plugin->GetExtension == null ? null : plugin->GetExtension(plugin, p);
    }

    ClapNativePlugin* Plugin => _plugin != null ? _plugin : throw new ObjectDisposedException(nameof(ClapPlugin));

    void ReadPorts()
    {
        var plugin = Plugin;
        if (_audioPortsExt != null)
        {
            AudioInputs = ReadAudioPorts(plugin, true);
            AudioOutputs = ReadAudioPorts(plugin, false);
        }
        if (_notePortsExt != null)
        {
            NoteInputs = ReadNotePorts(plugin, true);
            NoteOutputs = ReadNotePorts(plugin, false);
        }
        _noteInDialects = [.. NoteInputs.Select(p => p.Supported)];
        _noteOutDialects = [.. NoteOutputs.Select(p => p.Supported)];
    }

    List<ClapAudioPortDesc> ReadAudioPorts(ClapNativePlugin* plugin, bool input)
    {
        var ext = _audioPortsExt;
        var count = Math.Min(ext->Count(plugin, input ? (byte)1 : (byte)0), 64u);
        var list = new List<ClapAudioPortDesc>((int)count);
        for (uint i = 0; i < count; i++)
        {
            ClapAudioPortInfo info = default;
            if (ext->Get(plugin, i, input ? (byte)1 : (byte)0, &info) == 0) continue;
            list.Add(new ClapAudioPortDesc(info.Id, Utf8.Read(info.Name, ClapConstants.NameSize), (int)Math.Min(info.ChannelCount, 64u), info.Flags.HasFlag(ClapAudioPortFlags.IsMain)));
        }
        return list;
    }

    List<ClapNotePortDesc> ReadNotePorts(ClapNativePlugin* plugin, bool input)
    {
        var ext = _notePortsExt;
        var count = Math.Min(ext->Count(plugin, input ? (byte)1 : (byte)0), 16u);
        var list = new List<ClapNotePortDesc>((int)count);
        for (uint i = 0; i < count; i++)
        {
            ClapNotePortInfo info = default;
            if (ext->Get(plugin, i, input ? (byte)1 : (byte)0, &info) == 0) continue;
            list.Add(new ClapNotePortDesc(info.Id, Utf8.Read(info.Name, ClapConstants.NameSize), info.SupportedDialects, info.PreferredDialect));
        }
        return list;
    }

    bool IsMainThread => Environment.CurrentManagedThreadId == _mainThreadId;

    // ---- 動かす・止める ----

    /// <summary>動かし始める (main-thread)。動いていれば、止めてから動かし直す。</summary>
    public void Activate(double sampleRate, int maxFrames)
    {
        var plugin = Plugin;
        if (IsActive) Deactivate();
        SampleRate = sampleRate;
        MaxFrames = Math.Max(1, maxFrames);
        AllocateBuffers(MaxFrames);
        if (plugin->Activate(plugin, sampleRate, 1, (uint)MaxFrames) == 0)
            throw new InvalidOperationException($"CLAP のプラグインを動かせませんでした: {Descriptor.Name}");
        IsActive = true;
        _steadyTime = 0;
        LatencySamples = _latencyExt != null ? (int)Math.Min(_latencyExt->Get(plugin), int.MaxValue) : 0;
    }

    /// <summary>止める (main-thread。オーディオの処理を止めた状態で呼ぶ)。</summary>
    public void Deactivate()
    {
        if (!IsActive || _plugin == null) return;
        StopProcessing();
        _plugin->Deactivate(_plugin);
        IsActive = false;
    }

    /// <summary>処理を止める (オーディオの処理を止めた状態で、main-thread から呼んでよい。その間は audio-thread として扱う)。</summary>
    public void StopProcessing()
    {
        if (!IsProcessing || _plugin == null) return;
        var previous = t_audio;
        t_audio = true;
        try
        {
            _plugin->StopProcessing(_plugin);
        }
        finally
        {
            t_audio = previous;
            IsProcessing = false;
        }
    }

    /// <summary>
    /// 鳴っている声と、フィルターや残響の状態を消す (clap_plugin.reset)。オーディオの処理を止めた状態で、main-thread から呼んでよい。
    /// </summary>
    public void Reset()
    {
        if (!IsActive || _plugin == null) return;
        var previous = t_audio;
        t_audio = true;
        try
        {
            _plugin->Reset(_plugin);
        }
        finally
        {
            t_audio = previous;
        }
    }

    /// <summary>動かし直す (main-thread。オーディオの処理を止めた状態で呼ぶ)。遅延が変わったら知らせる。</summary>
    public void Restart()
    {
        if (!IsActive) return;
        var latency = LatencySamples;
        Activate(SampleRate, MaxFrames);
        if (LatencySamples != latency) LatencyChanged?.Invoke(this, EventArgs.Empty);
    }

    void AllocateBuffers(int frames)
    {
        if (_bufferFrames >= frames && _inputBuffers != null) return;
        FreeBuffers();
        _inputBuffers = AllocateBuffers(AudioInputs, frames);
        _outputBuffers = AllocateBuffers(AudioOutputs, frames);
        _bufferFrames = frames;
        _process->AudioInputs = _inputBuffers;
        _process->AudioOutputs = _outputBuffers;
        _process->AudioInputsCount = (uint)AudioInputs.Count;
        _process->AudioOutputsCount = (uint)AudioOutputs.Count;
    }

    static ClapAudioBuffer* AllocateBuffers(IReadOnlyList<ClapAudioPortDesc> ports, int frames)
    {
        var buffers = (ClapAudioBuffer*)NativeMemory.AllocZeroed((nuint)(Math.Max(1, ports.Count) * sizeof(ClapAudioBuffer)));
        for (int i = 0; i < ports.Count; i++)
        {
            var channels = ports[i].Channels;
            buffers[i].ChannelCount = (uint)channels;
            buffers[i].Data32 = (float**)NativeMemory.AllocZeroed((nuint)(Math.Max(1, channels) * sizeof(nint)));
            for (int c = 0; c < channels; c++) buffers[i].Data32[c] = (float*)NativeMemory.AllocZeroed((nuint)(frames * sizeof(float)));
        }
        return buffers;
    }

    void FreeBuffers()
    {
        FreeBuffers(_inputBuffers, AudioInputs.Count);
        FreeBuffers(_outputBuffers, AudioOutputs.Count);
        _inputBuffers = null;
        _outputBuffers = null;
        _bufferFrames = 0;
    }

    static void FreeBuffers(ClapAudioBuffer* buffers, int count)
    {
        if (buffers == null) return;
        for (int i = 0; i < count; i++)
        {
            for (int c = 0; c < buffers[i].ChannelCount; c++) NativeMemory.Free(buffers[i].Data32[c]);
            NativeMemory.Free(buffers[i].Data32);
        }
        NativeMemory.Free(buffers);
    }

    /// <summary>入力ポート port の channel 番目のチャンネルのバッファ (MaxFrames の長さ)。</summary>
    public Span<float> GetInputBuffer(int port, int channel) =>
        _inputBuffers != null && (uint)port < (uint)AudioInputs.Count && (uint)channel < _inputBuffers[port].ChannelCount
            ? new Span<float>(_inputBuffers[port].Data32[channel], _bufferFrames) : default;

    public Span<float> GetOutputBuffer(int port, int channel) =>
        _outputBuffers != null && (uint)port < (uint)AudioOutputs.Count && (uint)channel < _outputBuffers[port].ChannelCount
            ? new Span<float>(_outputBuffers[port].Data32[channel], _bufferFrames) : default;

    // ---- 処理 (audio-thread) ----

    /// <summary>
    /// ホストの時間情報を、次の Process に渡す (テンポ、再生中か、拍子、再生位置のサンプル数と 4 分音符の数)。
    /// 一度も呼ばなければ、時間情報を渡さない (プラグインは「自由に走っている」とみなす)。
    /// </summary>
    public void SetTransport(double tempo, bool playing, int numerator, int denominator, long samples, double ppq)
    {
        var t = _transport;
        var barLength = denominator > 0 ? 4.0 * numerator / denominator : 4.0;
        var barStart = Math.Floor(ppq / barLength) * barLength;
        t->Header.Size = (uint)sizeof(ClapEventTransport);
        t->Header.Time = 0;
        t->Header.SpaceId = ClapConstants.CoreEventSpaceId;
        t->Header.Type = ClapEventType.Transport;
        t->Header.Flags = ClapEventFlags.None;
        t->Flags = ClapTransportFlags.HasTempo | ClapTransportFlags.HasBeatsTimeline | ClapTransportFlags.HasSecondsTimeline | ClapTransportFlags.HasTimeSignature
                   | (playing ? ClapTransportFlags.IsPlaying : ClapTransportFlags.None);
        t->SongPosBeats = (long)Math.Round(ppq * ClapConstants.BeatTimeFactor);
        t->SongPosSeconds = SampleRate > 0 ? (long)Math.Round(samples / SampleRate * ClapConstants.SecTimeFactor) : 0;
        t->Tempo = tempo;
        t->TempoInc = 0;
        t->BarStart = (long)Math.Round(barStart * ClapConstants.BeatTimeFactor);
        t->BarNumber = (int)Math.Floor(ppq / barLength);
        t->TimeSigNumerator = (ushort)Math.Clamp(numerator, 1, ushort.MaxValue);
        t->TimeSigDenominator = (ushort)Math.Clamp(denominator, 1, ushort.MaxValue);
        _transportSet = true;
    }

    /// <summary>
    /// 次の Process に渡す MIDI を積む (メモリを確保しない)。ポートが MIDI の方言を受けないプラグインには、ノートオン / オフだけを
    /// CLAP のノートに直して渡し、ほかは捨てる。
    /// </summary>
    public bool EnqueueMidi(int offset, int port, byte status, byte data1, byte data2)
    {
        if ((uint)port >= (uint)_noteInDialects.Length) return false;
        var dialects = _noteInDialects[port];
        if (dialects.HasFlag(ClapNoteDialect.Midi)) return _in.AddMidi(offset, port, status, data1, data2);
        if (!dialects.HasFlag(ClapNoteDialect.Clap)) return false;
        var command = status & 0xF0;
        var channel = status & 0x0F;
        if (command == 0x90 && data2 > 0) return _in.AddNote(offset, ClapEventType.NoteOn, port, channel, data1 & 0x7F, data2 / 127.0);
        if (command == 0x80 || command == 0x90) return _in.AddNote(offset, ClapEventType.NoteOff, port, channel, data1 & 0x7F, data2 / 127.0);
        return false;
    }

    /// <summary>次の Process に渡す SysEx (F0 から F7 まで) を積む。MIDI の方言を受けないポートには渡さない。</summary>
    public bool EnqueueSysEx(int offset, int port, ReadOnlySpan<byte> data) =>
        (uint)port < (uint)_noteInDialects.Length && _noteInDialects[port].HasFlag(ClapNoteDialect.Midi) && _in.AddSysEx(offset, port, data);

    /// <summary>次の Process に渡すパラメータの変更を積む (audio-thread から。値はプラグインの単位)。</summary>
    public bool EnqueueParam(int offset, uint id, double value) => _in.AddParam(offset, id, null, value);

    /// <summary>
    /// 画面から、パラメータの値 (プラグインの単位) を変える。次の Process (処理していなければ <see cref="FlushParams"/>) で渡る。
    /// main-thread だけから呼ぶ。待ち行列があふれたら false。
    /// </summary>
    public bool QueueParamValue(uint id, double value)
    {
        var write = _queueWrite;
        var next = (write + 1) % ParamQueueSize;
        if (next == Volatile.Read(ref _queueRead)) return false;
        _queuedIds[write] = id;
        _queuedValues[write] = value;
        Volatile.Write(ref _queueWrite, next);
        return true;
    }

    void DrainQueuedParams()
    {
        var read = _queueRead;
        var write = Volatile.Read(ref _queueWrite);
        while (read != write)
        {
            _in.AddParam(0, _queuedIds[read], null, _queuedValues[read]);
            read = (read + 1) % ParamQueueSize;
        }
        Volatile.Write(ref _queueRead, read);
    }

    /// <summary>直近 (0.2 秒以内) に Process を呼んだか。呼んでいなければ、パラメータは <see cref="FlushParams"/> で渡す。</summary>
    public bool ProcessedRecently => Environment.TickCount64 - Volatile.Read(ref _lastProcessTicks) < 200;

    /// <summary>直前の Process (または FlushParams) でプラグインが出した MIDI。</summary>
    public ReadOnlySpan<ClapMidiOut> MidiOut => _midiOut.AsSpan(0, _midiOutCount);

    /// <summary>
    /// 1 ブロックを処理する (audio-thread)。frames は MaxFrames 以下。入力は GetInputBuffer に入れておき、出力は GetOutputBuffer から読む。
    /// 失敗したら (処理を始められない、プラグインがエラーを返した)、出力は無音のまま false を返す。
    /// </summary>
    public bool Process(int frames)
    {
        var plugin = _plugin;
        if (plugin == null || !IsActive || frames <= 0 || frames > _bufferFrames) return false;
        var previous = t_audio;
        t_audio = true;
        try
        {
            _midiOutCount = 0;
            if (!IsProcessing)
            {
                if (plugin->StartProcessing(plugin) == 0)
                {
                    _in.Clear();
                    return false;
                }
                IsProcessing = true;
            }

            DrainQueuedParams();
            _in.SortByTime();
            for (int i = 0; i < AudioInputs.Count; i++) _inputBuffers[i].ConstantMask = 0;
            for (int i = 0; i < AudioOutputs.Count; i++)
            {
                _outputBuffers[i].ConstantMask = 0;
                for (int c = 0; c < _outputBuffers[i].ChannelCount; c++) new Span<float>(_outputBuffers[i].Data32[c], frames).Clear();
            }

            _out.Clear();
            var process = _process;
            process->SteadyTime = _steadyTime;
            process->FramesCount = (uint)frames;
            process->Transport = _transportSet ? _transport : null;
            process->InEvents = _in.List;
            process->OutEvents = _out.List;
            var status = (ClapProcessStatus)plugin->Process(plugin, process);
            _steadyTime += frames;
            _in.Clear();
            Volatile.Write(ref _lastProcessTicks, Environment.TickCount64);

            if (status == ClapProcessStatus.Error)
            {
                for (int i = 0; i < AudioOutputs.Count; i++)
                    for (int c = 0; c < _outputBuffers[i].ChannelCount; c++) new Span<float>(_outputBuffers[i].Data32[c], frames).Clear();
                return false;
            }
            ExpandConstantOutputs(frames);
            CollectOutputEvents(frames);
            return true;
        }
        finally
        {
            t_audio = previous;
        }
    }

    /// <summary>
    /// constant_mask の付いた出力のチャンネルは、先頭の値がブロック全体の値という意味で、残りを埋めないプラグインがある。
    /// 後ろの処理は、すべての標本を読むので、ここで埋める。
    /// </summary>
    void ExpandConstantOutputs(int frames)
    {
        for (int i = 0; i < AudioOutputs.Count; i++)
        {
            var mask = _outputBuffers[i].ConstantMask;
            if (mask == 0) continue;
            for (int c = 0; c < _outputBuffers[i].ChannelCount && c < 64; c++)
            {
                if ((mask & (1UL << c)) == 0) continue;
                var data = new Span<float>(_outputBuffers[i].Data32[c], frames);
                data.Fill(data[0]);
            }
        }
    }

    void CollectOutputEvents(int frames)
    {
        for (int i = 0; i < _out.Count && _midiOutCount < _midiOut.Length; i++)
        {
            var e = _out[i];
            var offset = Math.Clamp((int)e->Time, 0, Math.Max(0, frames - 1));
            switch (e->Type)
            {
                case ClapEventType.Midi:
                {
                    var m = (ClapEventMidi*)e;
                    _midiOut[_midiOutCount++] = new ClapMidiOut(offset, m->PortIndex, m->Data[0], m->Data[1], m->Data[2]);
                    break;
                }
                case ClapEventType.NoteOn or ClapEventType.NoteOff:
                {
                    var n = (ClapEventNote*)e;
                    if (n->Key < 0 || n->Key > 127 || n->Channel < 0 || n->Channel > 15) break; // ワイルドカード (-1) は MIDI にできない
                    var velocity = (byte)Math.Clamp((int)Math.Round(n->Velocity * 127), e->Type == ClapEventType.NoteOn ? 1 : 0, 127);
                    var status = (byte)((e->Type == ClapEventType.NoteOn ? 0x90 : 0x80) | (n->Channel & 0x0F));
                    _midiOut[_midiOutCount++] = new ClapMidiOut(offset, Math.Max(0, (int)n->PortIndex), status, (byte)n->Key, velocity);
                    break;
                }
            }
        }
        _out.Clear();
    }

    /// <summary>
    /// 処理していない間に、積んだパラメータの変更をプラグインへ渡す (params.flush)。オーディオの処理を止めた状態で、main-thread から呼ぶ。
    /// 動いている (active) プラグインの flush は audio-thread の関数なので、その間は audio-thread として扱う。
    /// </summary>
    public void FlushParams()
    {
        var plugin = _plugin;
        if (plugin == null || _paramsExt == null) return;
        var previous = t_audio;
        t_audio = IsActive;
        try
        {
            DrainQueuedParams();
            _in.SortByTime();
            _out.Clear();
            _paramsExt->Flush(plugin, _in.List, _out.List);
            _in.Clear();
            _out.Clear();
        }
        finally
        {
            t_audio = previous;
        }
    }

    // ---- パラメータ (main-thread) ----

    public bool HasParams => _paramsExt != null;

    /// <summary>パラメータの一覧。プラグインが一覧の変更を知らせてくるまで、作り直さない。</summary>
    public IReadOnlyList<ClapParamDesc> GetParams()
    {
        if (_params is { } cached) return cached;
        var plugin = _plugin;
        if (plugin == null || _paramsExt == null) return [];
        var count = Math.Min(_paramsExt->Count(plugin), 100_000u);
        var list = new List<ClapParamDesc>((int)count);
        for (uint i = 0; i < count; i++)
        {
            ClapParamInfo info = default;
            if (_paramsExt->GetInfo(plugin, i, &info) == 0) continue;
            list.Add(new ClapParamDesc(info.Id, Utf8.Read(info.Name, ClapConstants.NameSize), Utf8.Read(info.Module, ClapConstants.PathSize),
                info.MinValue, info.MaxValue, info.DefaultValue, info.Flags));
        }
        _params = [.. list];
        return _params;
    }

    public bool TryGetParamValue(uint id, out double value)
    {
        value = 0;
        var plugin = _plugin;
        if (plugin == null || _paramsExt == null) return false;
        double v;
        if (_paramsExt->GetValue(plugin, id, &v) == 0) return false;
        value = v;
        return true;
    }

    /// <summary>値を、プラグインが表示する文字にする。できなければ null。</summary>
    public string? ParamValueToText(uint id, double value)
    {
        var plugin = _plugin;
        if (plugin == null || _paramsExt == null || _paramsExt->ValueToText == null) return null;
        const int capacity = 256;
        var buffer = stackalloc byte[capacity];
        buffer[0] = 0;
        if (_paramsExt->ValueToText(plugin, id, value, buffer, capacity) == 0) return null;
        buffer[capacity - 1] = 0;
        return Utf8.Read(buffer);
    }

    // ---- 状態 (main-thread) ----

    public bool HasState => _stateExt != null;

    /// <summary>状態をバイト列にする。状態を持たないプラグイン・書き出しに失敗したときは null。</summary>
    public byte[]? SaveState()
    {
        var plugin = _plugin;
        if (plugin == null || _stateExt == null) return null;
        using var stream = new MemoryStream();
        var handle = GCHandle.Alloc(stream);
        try
        {
            var native = new ClapOStream { Ctx = (void*)GCHandle.ToIntPtr(handle), Write = &StreamWrite };
            return _stateExt->Save(plugin, &native) != 0 ? stream.ToArray() : null;
        }
        finally
        {
            handle.Free();
        }
    }

    /// <summary>状態を戻す。プラグインが受け付けなければ例外。</summary>
    public void LoadState(ReadOnlySpan<byte> state)
    {
        var plugin = Plugin;
        if (_stateExt == null) throw new NotSupportedException("このプラグインは、状態の読み込みに対応していません");
        fixed (byte* data = state)
        {
            var source = new ReadSource { Data = data, Length = state.Length };
            var native = new ClapIStream { Ctx = &source, Read = &StreamRead };
            if (_stateExt->Load(plugin, &native) == 0) throw new InvalidDataException("プラグインが状態を読み込めませんでした");
        }
        // 読み込んだ値は、次の get_value で読める。一覧そのもの (名前や範囲) が変わることもあるので、作り直す
        _params = null;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct ReadSource
    {
        public byte* Data;
        public long Length;
        public long Position;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    static long StreamRead(ClapIStream* stream, void* buffer, ulong size)
    {
        if (stream == null || stream->Ctx == null || buffer == null) return -1;
        var source = (ReadSource*)stream->Ctx;
        var count = (long)Math.Min(size, (ulong)(source->Length - source->Position));
        if (count <= 0) return 0;
        Buffer.MemoryCopy(source->Data + source->Position, buffer, count, count);
        source->Position += count;
        return count;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    static long StreamWrite(ClapOStream* stream, void* buffer, ulong size)
    {
        try
        {
            if (stream == null || stream->Ctx == null || buffer == null) return -1;
            if (GCHandle.FromIntPtr((nint)stream->Ctx).Target is not MemoryStream target) return -1;
            var count = (int)Math.Min(size, int.MaxValue);
            target.Write(new ReadOnlySpan<byte>(buffer, count));
            return count;
        }
        catch
        {
            return -1;
        }
    }

    // ---- プリセット (preset-load。main-thread) ----

    /// <summary>preset-discovery で見つけたプリセットを読み込めるか (clap.preset-load を持つか)。</summary>
    public bool HasPresetLoad => _presetLoadExt != null && _presetLoadExt->FromLocation != null;

    string? _presetError;

    /// <summary>プリセットを読み込む (preset-load の from_location)。プラグインが断ったら、知らせてきた理由を付けて例外にする。</summary>
    public void LoadPreset(ClapPreset preset)
    {
        var plugin = Plugin;
        if (!HasPresetLoad) throw new NotSupportedException("このプラグインは、プリセットの読み込みに対応していません");
        var location = preset.Location == null ? null : Utf8.Allocate(preset.Location);
        var loadKey = preset.LoadKey == null ? null : Utf8.Allocate(preset.LoadKey);
        byte* ansi = null;
        try
        {
            _presetError = null;
            var loaded = _presetLoadExt->FromLocation(plugin, preset.LocationKind, location, loadKey) != 0;
            // UTF-8 のパスで断られたら、ANSI のパスでもう一度試す (受け取ったパスを ANSI として開くプラグインのため。一覧作りと同じ)
            if (!loaded && preset.Location != null && (ansi = Utf8.AllocateAnsiPath(preset.Location)) != null)
            {
                _presetError = null;
                loaded = _presetLoadExt->FromLocation(plugin, preset.LocationKind, ansi, loadKey) != 0;
            }
            if (!loaded) throw new InvalidOperationException(_presetError ?? $"プリセット「{preset.Name}」を読み込めませんでした");
        }
        finally
        {
            if (location != null) NativeMemory.Free(location);
            if (loadKey != null) NativeMemory.Free(loadKey);
            if (ansi != null) Marshal.FreeHGlobal((nint)ansi);
        }
        // 読み込んだプリセットで、パラメータの一覧 (名前や範囲) が変わることもあるので、作り直す
        _params = null;
    }

    /// <summary>
    /// プリセットが読み込まれた (preset-load の loaded。プラグインの画面で選んだときも来る)。種類、場所、load_key。main-thread で呼ばれる。
    /// </summary>
    public event Action<uint, string?, string?>? PresetLoaded;

    void OnPresetLoaded(uint kind, byte* location, byte* loadKey)
    {
        var path = location == null ? null : Utf8.ReadPath(location);
        var key = loadKey == null ? null : Utf8.Read(loadKey);
        if (IsMainThread) PresetLoaded?.Invoke(kind, path, key);
        else _mainContext?.Post(static s =>
        {
            var (plugin, k, p, l) = ((ClapPlugin, uint, string?, string?))s!;
            if (!plugin._disposed) plugin.PresetLoaded?.Invoke(k, p, l);
        }, (this, kind, path, key));
    }

    void OnPresetError(byte* location, int osError, byte* message)
    {
        var text = message != null ? Utf8.Read(message) : "";
        if (text.Length == 0) text = $"プリセットを読み込めませんでした (OS のエラー {osError})";
        _presetError = text;
        if (!t_audio) Log?.Invoke(ClapLogSeverity.Warning, location != null ? $"{text}: {Utf8.ReadPath(location)}" : text);
    }

    // ---- エディタ (main-thread) ----

    /// <summary>Windows の窓に埋め込めるエディタを持つか。</summary>
    public bool HasGui
    {
        get
        {
            var plugin = _plugin;
            if (plugin == null || _guiExt == null) return false;
            fixed (byte* api = Utf8.Terminated(ClapConstants.WindowApiWin32)) return _guiExt->IsApiSupported(plugin, api, 0) != 0;
        }
    }

    bool _guiCreated;

    public bool GuiCreate()
    {
        var plugin = Plugin;
        if (_guiExt == null || _guiCreated) return false;
        fixed (byte* api = Utf8.Terminated(ClapConstants.WindowApiWin32))
            _guiCreated = _guiExt->Create(plugin, api, 0) != 0;
        return _guiCreated;
    }

    public void GuiDestroy()
    {
        if (!_guiCreated || _plugin == null) return;
        _guiCreated = false;
        _guiExt->Destroy(_plugin);
    }

    public bool GuiSetScale(double scale) => _guiCreated && _guiExt->SetScale(Plugin, scale) != 0;

    public (int Width, int Height)? GuiGetSize()
    {
        if (!_guiCreated) return null;
        uint width = 0, height = 0;
        if (_guiExt->GetSize(Plugin, &width, &height) == 0 || width == 0 || height == 0) return null;
        return ((int)Math.Min(width, 16384u), (int)Math.Min(height, 16384u));
    }

    public bool GuiCanResize => _guiCreated && _guiExt->CanResize(Plugin) != 0;

    public (int Width, int Height) GuiAdjustSize(int width, int height)
    {
        if (!_guiCreated) return (width, height);
        uint w = (uint)Math.Max(1, width), h = (uint)Math.Max(1, height);
        return _guiExt->AdjustSize(Plugin, &w, &h) != 0 ? ((int)w, (int)h) : (width, height);
    }

    public bool GuiSetSize(int width, int height) => _guiCreated && _guiExt->SetSize(Plugin, (uint)Math.Max(1, width), (uint)Math.Max(1, height)) != 0;

    public bool GuiSetParent(nint hwnd)
    {
        if (!_guiCreated) return false;
        fixed (byte* api = Utf8.Terminated(ClapConstants.WindowApiWin32))
        {
            var window = new ClapWindow { Api = api, Handle = (void*)hwnd };
            return _guiExt->SetParent(Plugin, &window) != 0;
        }
    }

    public bool GuiShow() => _guiCreated && _guiExt->Show(Plugin) != 0;

    public bool GuiHide() => _guiCreated && _guiExt->Hide(Plugin) != 0;

    // ---- main-thread への頼み ----

    void Request(int bit)
    {
        var old = Interlocked.Or(ref _pending, bit);
        if ((old & bit) == 0 && _mainContext != null) MainThreadPump.Signal();
    }

    /// <summary>作業用のスレッドから: 頼みがあれば、画面スレッドへ渡す (1 回だけ)。</summary>
    internal void PostIfPending()
    {
        if (_disposed || _mainContext == null || Volatile.Read(ref _pending) == 0) return;
        if (Interlocked.Exchange(ref _posted, 1) != 0) return;
        _mainContext.Post(static s =>
        {
            var plugin = (ClapPlugin)s!;
            Volatile.Write(ref plugin._posted, 0);
            plugin.PumpMainThread();
        }, this);
    }

    /// <summary>
    /// プラグインからの頼み (on_main_thread の呼び出し、動かし直し、パラメータの受け渡し、タイマー) を処理する (main-thread)。
    /// 画面スレッドがあれば自動で呼ばれる。ない (テストなど) ときは、main-thread で動くノードの操作のたびに呼ぶ。
    /// </summary>
    public void PumpMainThread()
    {
        if (_disposed || _plugin == null || !IsMainThread) return;
        var bits = Interlocked.Exchange(ref _pending, 0);
        try
        {
            if ((bits & PendingCallback) != 0 && _plugin->OnMainThread != null) _plugin->OnMainThread(_plugin);
            if ((bits & PendingRestart) != 0)
            {
                if (RestartRequested is { } restart) restart(this, EventArgs.Empty);
                else Restart();
            }
            if ((bits & PendingFlush) != 0 && !ProcessedRecently)
            {
                if (FlushRequested is { } flush) flush(this, EventArgs.Empty);
                else FlushParams();
            }
            if (_mainContext == null) RunDueTimers();
        }
        catch (Exception ex)
        {
            Log?.Invoke(ClapLogSeverity.Error, $"main-thread の処理に失敗しました: {ex.Message}");
        }
    }

    void OnLog(ClapLogSeverity severity, byte* message)
    {
        // オーディオスレッドでは、文字列を作らない (メモリを確保するため)
        if (t_audio || Log is not { } log) return;
        log(severity, Utf8.Read(message));
    }

    void OnParamsRescan(ClapParamRescanFlags flags)
    {
        if ((flags & (ClapParamRescanFlags.Info | ClapParamRescanFlags.All)) != 0) _params = null;
    }

    void OnGuiResizeRequested(int width, int height)
    {
        if (IsMainThread) GuiResizeRequested?.Invoke(width, height);
        else _mainContext?.Post(static s =>
        {
            var (plugin, w, h) = ((ClapPlugin, int, int))s!;
            if (!plugin._disposed) plugin.GuiResizeRequested?.Invoke(w, h);
        }, (this, width, height));
    }

    // ---- 片付け ----

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try
        {
            if (_plugin != null)
            {
                try { GuiDestroy(); } catch { }
                try { Deactivate(); } catch { }
                var plugin = _plugin;
                _plugin = null;
                plugin->Destroy(plugin);
            }
        }
        finally
        {
            // 破棄が失敗しても、タイマー・登録・メモリ・DLL は手放す
            StopAllTimers();
            MainThreadPump.Unregister(this);
            FreeBuffers();
            _in.Dispose();
            _out.Dispose();
            NativeMemory.Free(_process);
            NativeMemory.Free(_transport);
            NativeMemory.Free(_host);
            if (_self.IsAllocated) _self.Free();
            _module.Dispose();
        }
    }
}
