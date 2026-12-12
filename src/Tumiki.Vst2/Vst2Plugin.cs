// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using Tumiki.Vst2.Interop;

namespace Tumiki.Vst2;

/// <summary>プラグインから受け取った MIDI メッセージ。</summary>
public readonly record struct Vst2MidiOut(int Offset, byte Status, byte Data1, byte Data2);

/// <summary>VST2 プラグイン 1 インスタンス。</summary>
public sealed unsafe class Vst2Plugin : IDisposable
{
    const int MaxEvents = Vst2EventBuffers.MaxEvents;

    const int StringBufferSize = 512;

    static readonly ConcurrentDictionary<nint, Vst2Plugin> s_instances = new();
    [ThreadStatic] static Vst2Plugin? s_loading;

    static readonly HashSet<string> s_hostSupports =
    [
        "acceptIOChanges", "startStopProcess", "shellCategory", "sizeWindow",
        "sendVstEvents", "receiveVstEvents", "sendVstMidiEvent", "receiveVstMidiEvent",
        "sendVstMidiEventFlagIsRealtime", "sendVstTimeInfo",
    ];

    // ホストの時間情報 (audioMasterGetTime で返す。次の呼び出しまで有効)
    readonly VstTimeInfo* _timeInfo;
    long _samplePosition;

    readonly nint _module;
    VstEffect* _effect;
    readonly int _shellId;

    readonly Vst2EventBuffers _eventBuffers = new();

    // プラグイン→ホストの MIDI
    readonly Vst2MidiOut[] _midiOut = new Vst2MidiOut[MaxEvents];
    int _midiOutCount;

    readonly Vst2AudioBuffers _audioBuffers = new();

    public string Path { get; }
    public float SampleRate { get; private set; } = 44100;
    public int BlockSize { get; private set; } = 512;
    public bool IsResumed { get; private set; }

    /// <summary>ホストのコールバックの記録先 (試作用。オーディオスレッドからも呼ばれる)。</summary>
    public Action<string>? CallbackLog { get; set; }

    public bool IoChanged { get; set; }

    /// <summary>ホストのテンポ (BPM)。プラグインに時間情報として渡す。</summary>
    public double Tempo { get; set; } = 120;

    /// <summary>再生中として時間情報を渡すか (ppq の位置が進む)。</summary>
    public bool IsTransportPlaying { get; set; }

    int _timeSigNumerator = 4;
    int _timeSigDenominator = 4;
    long _hostSamples;
    double _hostPpq;
    bool _hostTimeSet;

    /// <summary>
    /// ホストの時間情報を、ブロックの先頭で渡す (テンポ、再生中か、拍子、再生位置のサンプル数と 4 分音符の数)。
    /// 一度でも呼ぶと、以後はこの値をプラグインへ返す。呼ばないときは、テンポ・再生中の設定とサンプル数から作った値を返す。
    /// </summary>
    public void SetTransport(double tempo, bool playing, int numerator, int denominator, long samples, double ppq)
    {
        Tempo = tempo;
        IsTransportPlaying = playing;
        _timeSigNumerator = numerator;
        _timeSigDenominator = denominator;
        _hostSamples = samples;
        _hostPpq = ppq;
        _hostTimeSet = true;
    }

    /// <summary>入出力の数や遅延が変わったと、プラグインが知らせてきた (任意のスレッドから)。</summary>
    public event EventHandler? IoModified;

    /// <summary>プラグインが、エディタの窓の大きさを変えるよう求めてきた (幅, 高さ。画面のピクセル)。</summary>
    public event Action<int, int>? EditorResizeRequested;

    Vst2Plugin(string path, nint module, int shellId)
    {
        Path = path;
        _module = module;
        _shellId = shellId;
        _timeInfo = (VstTimeInfo*)NativeMemory.AllocZeroed((nuint)sizeof(VstTimeInfo));
        _directory = Marshal.StringToHGlobalAnsi(System.IO.Path.GetDirectoryName(path) ?? "");
    }

    // GetEffectDirectory で返す、プラグインのフォルダ (ANSI)
    readonly nint _directory;

    public static Vst2Plugin Load(string path, int shellId = 0, Action<string>? callbackLog = null)
    {
        var module = NativeLibrary.Load(path);
        if (!NativeLibrary.TryGetExport(module, "VSTPluginMain", out var entry) &&
            !NativeLibrary.TryGetExport(module, "main", out entry))
        {
            NativeLibrary.Free(module);
            throw new InvalidOperationException($"VST2 のエントリポイントがありません: {path}");
        }

        var plugin = new Vst2Plugin(path, module, shellId) { CallbackLog = callbackLog };
        s_loading = plugin;
        try
        {
            var main = (delegate* unmanaged[Cdecl]<delegate* unmanaged[Cdecl]<VstEffect*, int, int, nint, byte*, float, nint>, VstEffect*>)entry;
            var effect = main(&HostCallback);
            if (effect == null || effect->MagicNumber != VstConstants.MagicNumber)
                throw new InvalidOperationException($"VST2 プラグインを作れませんでした: {path}");
            plugin._effect = effect;
            s_instances[(nint)effect] = plugin;
        }
        catch
        {
            plugin.Dispose();
            throw;
        }
        finally
        {
            s_loading = null;
        }

        plugin.Dispatch(VstEffectOpcode.Create);
        return plugin;
    }

    public VstEffect* Effect => _effect;
    public int NumInputs => _effect->NumInputs;
    public int NumOutputs => _effect->NumOutputs;
    public int NumParams => _effect->NumParams;
    public int NumPrograms => _effect->NumPrograms;
    public int UniqueId => _effect->UniqueId;
    public int InitialDelay => _effect->Delay;
    public VstEffectFlags Flags => _effect->Flags;
    public VstEffectCategory Category => (VstEffectCategory)Dispatch(VstEffectOpcode.Category);
    public int VstVersion => (int)Dispatch(VstEffectOpcode.VstVersion);

    public string EffectName => GetString(VstEffectOpcode.EffectName);
    public string VendorName => GetString(VstEffectOpcode.VendorName);
    public string ProductName => GetString(VstEffectOpcode.ProductName);

    public int Version => _effect->Version;

    public nint Dispatch(VstEffectOpcode opcode, int index = 0, nint value = 0, void* ptr = null, float opt = 0)
    {
        var effect = _effect;
        if (effect == null) throw new ObjectDisposedException(nameof(Vst2Plugin));
        return effect->Control(effect, (int)opcode, index, value, ptr, opt);
    }

    /// <summary>canDo の問い合わせ。1=対応、-1=非対応、0=不明。</summary>
    public int CanDo(string feature)
    {
        var bytes = Encoding.ASCII.GetBytes(feature + "\0");
        fixed (byte* p = bytes)
            return (int)Dispatch(VstEffectOpcode.Supports, 0, 0, p);
    }

    /// <summary>
    /// 入力・出力の 1 本 (ピン) の性質を問い合わせる。答えられないプラグインでは null。
    /// VstPinProperties: ラベル 64 バイト、フラグ 4、配置 4、短いラベル 6、予約 48 (全体で 128 バイトに切り上げ)。
    /// </summary>
    public Vst2PinInfo? GetPinProperties(bool input, int index)
    {
        var buffer = stackalloc byte[128];
        new Span<byte>(buffer, 128).Clear();
        if (Dispatch(input ? VstEffectOpcode.InputGetProperties : VstEffectOpcode.OutputGetProperties, index, 0, buffer) == 0) return null;
        var flags = *(int*)(buffer + 64);
        return new Vst2PinInfo(
            Encoding.ASCII.GetString(buffer, 64).TrimEnd('\0'),
            Encoding.ASCII.GetString(buffer + 72, 6).TrimEnd('\0'),
            (flags & 1) != 0,
            (flags & 2) != 0);
    }

    public string GetProgramName(int index)
    {
        // GetProgramName は現在のプログラム名を返す。指定番号の名前を取るには一時的に切り替える。
        var current = (int)Dispatch(VstEffectOpcode.GetProgram);
        if (index != current) Dispatch(VstEffectOpcode.SetProgram, 0, index);
        var name = GetString(VstEffectOpcode.GetProgramName);
        if (index != current) Dispatch(VstEffectOpcode.SetProgram, 0, current);
        return name;
    }

    /// <summary>プログラムを切り替えずに、index 番の名前を取る (effGetProgramNameIndexed)。対応していなければ null。</summary>
    public string? GetProgramNameIndexed(int index)
    {
        var buffer = stackalloc byte[StringBufferSize];
        new Span<byte>(buffer, StringBufferSize).Clear();
        if (Dispatch(VstEffectOpcode.GetProgramNameIndexed, index, 0, buffer) == 0) return null;
        var name = Marshal.PtrToStringAnsi((nint)buffer);
        return string.IsNullOrEmpty(name) ? null : name;
    }

    public int CurrentProgram => (int)Dispatch(VstEffectOpcode.GetProgram);

    public void SetProgram(int index)
    {
        Dispatch(VstEffectOpcode.ProgramSetBegin);
        Dispatch(VstEffectOpcode.SetProgram, 0, index);
        Dispatch(VstEffectOpcode.ProgramSetEnd);
    }

    public string CurrentProgramName => GetString(VstEffectOpcode.GetProgramName);

    public void SetProgramName(string name)
    {
        var bytes = Encoding.ASCII.GetBytes((name.Length > 27 ? name[..27] : name) + "\0");
        fixed (byte* p = bytes) Dispatch(VstEffectOpcode.SetProgramName, 0, 0, p);
    }

    public string GetParameterName(int index) => GetString(VstEffectOpcode.ParamGetName, index);

    public string GetParameterDisplay(int index) => GetString(VstEffectOpcode.ParamGetValue, index);

    public string GetParameterLabel(int index) => GetString(VstEffectOpcode.ParamGetLabel, index);

    public float GetParameter(int index) => _effect->GetParameter(_effect, (uint)index);

    public void SetParameter(int index, float value) => _effect->SetParameter(_effect, (uint)index, Math.Clamp(value, 0f, 1f));

    // ---- エディタ ----

    public bool HasEditor => Flags.HasFlag(VstEffectFlags.Editor);

    /// <summary>エディタの大きさ (ピクセル)。取れなければ null。</summary>
    public (int Width, int Height)? GetEditorSize()
    {
        VstRect* rect = null;
        Dispatch(VstEffectOpcode.EditorGetRect, 0, 0, &rect);
        if (rect == null) return null;
        var size = (Width: rect->Right - rect->Left, Height: rect->Bottom - rect->Top);
        return size.Width > 0 && size.Height > 0 ? size : null;
    }

    /// <summary>親のウィンドウにエディタを開く。大きさは GetEditorSize で取る (開いた後に変わるプラグインがある)。</summary>
    public void OpenEditor(nint parentWindow)
    {
        GetEditorSize(); // 開く前に問い合わせを求めるプラグインがある
        Dispatch(VstEffectOpcode.EditorOpen, 0, 0, (void*)parentWindow);
    }

    public void CloseEditor() => Dispatch(VstEffectOpcode.EditorClose);

    /// <summary>エディタを動かし続けるために、画面スレッドから定期的に呼ぶ。</summary>
    public void EditorIdle() => Dispatch(VstEffectOpcode.EditorKeepAlive);

    // ---- 状態とプリセット ----

    /// <summary>
    /// 状態をバイト列にする。チャンク対応のプラグインはバンクのチャンク (.fxb の FBCh) で、それ以外は今のプログラムの
    /// パラメータ (.fxp の FxCk) で保存する。どちらも LoadState で戻せる。
    /// </summary>
    public byte[] SaveState() => Flags.HasFlag(VstEffectFlags.Chunks) && GetChunk(false) is { } chunk
        ? FxFile.WriteBank(new FxBank(UniqueId, Version, CurrentProgram, null, chunk))
        : SaveProgramFile();

    public void LoadState(ReadOnlySpan<byte> state)
    {
        if (FxFile.IsBank(state)) LoadBankFile(state);
        else LoadProgramFile(state);
    }

    public byte[] SaveProgramFile()
    {
        var name = CurrentProgramName;
        if (Flags.HasFlag(VstEffectFlags.Chunks) && GetChunk(true) is { } chunk)
            return FxFile.WriteProgram(new FxProgram(UniqueId, Version, name, null, chunk));
        return FxFile.WriteProgram(new FxProgram(UniqueId, Version, name, ReadParameters(), null));
    }

    public void LoadProgramFile(ReadOnlySpan<byte> file) => ApplyProgram(CheckId(FxFile.ReadProgram(file)));

    public byte[] SaveBankFile()
    {
        if (Flags.HasFlag(VstEffectFlags.Chunks) && GetChunk(false) is { } chunk)
            return FxFile.WriteBank(new FxBank(UniqueId, Version, CurrentProgram, null, chunk));

        // パラメータ方式のプラグインは、全プログラムを順に切り替えて読む
        var original = CurrentProgram;
        var programs = new List<FxProgram>(NumPrograms);
        for (int i = 0; i < NumPrograms; i++)
        {
            SetProgram(i);
            programs.Add(new FxProgram(UniqueId, Version, CurrentProgramName, ReadParameters(), null));
        }
        SetProgram(original);
        return FxFile.WriteBank(new FxBank(UniqueId, Version, original, programs, null));
    }

    public void LoadBankFile(ReadOnlySpan<byte> file)
    {
        var bank = FxFile.ReadBank(file);
        if (bank.FxId != UniqueId) throw new InvalidDataException("別のプラグインのプリセットです");
        if (bank.Chunk != null)
        {
            SetChunk(bank.Chunk, false);
            return;
        }
        var programs = bank.Programs ?? [];
        for (int i = 0; i < Math.Min(programs.Count, NumPrograms); i++)
        {
            SetProgram(i);
            ApplyProgram(programs[i]);
        }
        if (bank.CurrentProgram >= 0 && bank.CurrentProgram < NumPrograms) SetProgram(bank.CurrentProgram);
    }

    float[] ReadParameters()
    {
        var values = new float[Math.Max(0, NumParams)];
        for (int i = 0; i < values.Length; i++) values[i] = GetParameter(i);
        return values;
    }

    FxProgram CheckId(FxProgram program)
    {
        if (program.FxId != UniqueId) throw new InvalidDataException("別のプラグインのプリセットです");
        return program;
    }

    void ApplyProgram(FxProgram program)
    {
        if (program.Chunk != null) SetChunk(program.Chunk, true);
        else if (program.Params != null)
            for (int i = 0; i < Math.Min(program.Params.Length, NumParams); i++) SetParameter(i, program.Params[i]);
        if (program.Name.Length > 0) SetProgramName(program.Name);
    }

    /// <summary>シェルの中のプラグイン (ID と名前) を列挙する。</summary>
    public List<(int Id, string Name)> EnumerateShell()
    {
        var list = new List<(int, string)>();
        var buffer = stackalloc byte[StringBufferSize];
        while (true)
        {
            new Span<byte>(buffer, StringBufferSize).Clear();
            var id = (int)Dispatch(VstEffectOpcode.ContainerNextEffectId, 0, 0, buffer);
            if (id == 0) break;
            list.Add((id, Marshal.PtrToStringAnsi((nint)buffer) ?? ""));
        }
        return list;
    }

    public byte[]? GetChunk(bool program)
    {
        if (!Flags.HasFlag(VstEffectFlags.Chunks)) return null;
        void* data = null;
        var size = (int)Dispatch(VstEffectOpcode.GetChunkData, program ? 1 : 0, 0, &data);
        if (size <= 0 || data == null) return null;
        return new ReadOnlySpan<byte>(data, size).ToArray();
    }

    public void SetChunk(ReadOnlySpan<byte> chunk, bool program)
    {
        fixed (byte* p = chunk)
            Dispatch(VstEffectOpcode.SetChunkData, program ? 1 : 0, chunk.Length, p);
    }

    public void Setup(float sampleRate, int blockSize)
    {
        if (IsResumed) throw new InvalidOperationException("処理中は設定を変えられません");
        SampleRate = sampleRate;
        BlockSize = blockSize;
        Dispatch(VstEffectOpcode.SetSampleRate, 0, 0, null, sampleRate);
        Dispatch(VstEffectOpcode.SetBlockSize, 0, blockSize);
        _audioBuffers.Allocate(NumInputs, NumOutputs, BlockSize);
    }

    public void Resume()
    {
        if (IsResumed) return;
        Dispatch(VstEffectOpcode.SuspendResume, 0, 1);
        Dispatch(VstEffectOpcode.ProcessBegin);
        IsResumed = true;
    }

    public void Suspend()
    {
        if (!IsResumed) return;
        Dispatch(VstEffectOpcode.ProcessEnd);
        Dispatch(VstEffectOpcode.SuspendResume, 0, 0);
        IsResumed = false;
    }

    public Span<float> GetInputBuffer(int channel) => _audioBuffers.Input(channel);
    public Span<float> GetOutputBuffer(int channel) => _audioBuffers.Output(channel);

    /// <summary>次の Process に渡す MIDI を積む。オーディオスレッドでメモリを確保しない。</summary>
    public bool EnqueueMidi(int offset, byte status, byte data1, byte data2) => _eventBuffers.EnqueueMidi(offset, status, data1, data2);

    /// <summary>次の Process に渡す SysEx の本体を固定領域へ写す。上限を超える場合は false。</summary>
    public bool EnqueueSysEx(int offset, ReadOnlySpan<byte> data) => _eventBuffers.EnqueueSysEx(offset, data);

    internal int PendingEventCount => _eventBuffers.PendingEventCount;

    internal List<(VstEventType Type, int Offset, byte[] Data)> PendingEvents() => _eventBuffers.PendingEvents();

    /// <summary>直前の Process でプラグインが出した MIDI。</summary>
    public ReadOnlySpan<Vst2MidiOut> MidiOut => _midiOut.AsSpan(0, _midiOutCount);

    public void Process(int frames)
    {
        _midiOutCount = 0;
        if (_eventBuffers.PendingEventCount > 0)
        {
            Dispatch(VstEffectOpcode.Event, 0, 0, _eventBuffers.Prepare());
            _eventBuffers.Clear();
        }
        for (int i = 0; i < NumOutputs; i++) _audioBuffers.Output(i).Clear();
        var effect = _effect;
        if (effect->ProcessFloat != null) effect->ProcessFloat(effect, _audioBuffers.Inputs, _audioBuffers.Outputs, frames);
        else if (effect->Process != null) effect->Process(effect, _audioBuffers.Inputs, _audioBuffers.Outputs, frames); // 古いプラグイン: 出力に足し込む方式 (出力は消してある)
        _samplePosition += frames;
    }

    string GetString(VstEffectOpcode opcode, int index = 0)
    {
        var buffer = stackalloc byte[StringBufferSize];
        new Span<byte>(buffer, StringBufferSize).Clear();
        Dispatch(opcode, index, 0, buffer);
        return Marshal.PtrToStringAnsi((nint)buffer) ?? "";
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    static nint HostCallback(VstEffect* effect, int opcode, int index, nint value, byte* ptr, float opt)
    {
        Vst2Plugin? plugin = null;
        if (effect != null) s_instances.TryGetValue((nint)effect, out plugin);
        plugin ??= s_loading;

        try
        {
            var result = plugin?.OnHostCallback((VstHostOpcode)opcode, index, value, ptr, opt) ?? DefaultCallback((VstHostOpcode)opcode);
            plugin?.CallbackLog?.Invoke($"host 0x{opcode:X2} index={index} value={value} ptr={(nint)ptr:X} opt={opt} -> {result}" +
                (opcode == (int)VstHostOpcode.Supports && ptr != null ? $" \"{Marshal.PtrToStringAnsi((nint)ptr)}\"" : ""));
            return result;
        }
        catch
        {
            return 0;
        }
    }

    static nint DefaultCallback(VstHostOpcode opcode) => opcode == VstHostOpcode.VstVersion ? VstConstants.HostVstVersion : 0;

    nint OnHostCallback(VstHostOpcode opcode, int index, nint value, byte* ptr, float opt)
    {
        switch (opcode)
        {
            case VstHostOpcode.VstVersion: return VstConstants.HostVstVersion;
            case VstHostOpcode.CurrentEffectId: return _shellId;
            case VstHostOpcode.KeepAliveOrIdle: return 0;
            case VstHostOpcode.WantMidi: return 1;
            case VstHostOpcode.GetTime: return FillTimeInfo();
            case VstHostOpcode.Event: ReceiveEvents(ptr); return 1;
            case VstHostOpcode.IoModified:
                IoChanged = true;
                IoModified?.Invoke(this, EventArgs.Empty);
                return 1;
            case VstHostOpcode.EditorResize:
                EditorResizeRequested?.Invoke(index, (int)value);
                return 1;
            case VstHostOpcode.GetSampleRate: return (nint)SampleRate;
            case VstHostOpcode.GetBlockSize: return BlockSize;
            case VstHostOpcode.VendorName: return CopyString(ptr, "Tumiki", 64);
            case VstHostOpcode.ProductName: return CopyString(ptr, "Tumiki", 64);
            case VstHostOpcode.VendorVersion: return 1;
            case VstHostOpcode.Supports:
                return ptr != null && s_hostSupports.Contains(Marshal.PtrToStringAnsi((nint)ptr) ?? "") ? 1 : 0;
            case VstHostOpcode.Language: return 1;
            case VstHostOpcode.GetEffectDirectory: return _directory;
            case VstHostOpcode.EditorUpdate: return 1;
            case VstHostOpcode.ParamStartEdit:
            case VstHostOpcode.ParamStopEdit: return 1;
            default: return 0;
        }
    }

    /// <summary>時間情報を作って、そのポインタを返す。拍子は 4/4 固定、位置はサンプル数から計算する。</summary>
    nint FillTimeInfo()
    {
        var t = _timeInfo;
        var rate = SampleRate;
        var seconds = _samplePosition / (double)rate;
        var ppq = _hostTimeSet ? _hostPpq : IsTransportPlaying ? seconds * Tempo / 60.0 : 0;
        var barLength = 4.0 * _timeSigNumerator / _timeSigDenominator;
        t->SamplePosition = _hostTimeSet ? _hostSamples : _samplePosition;
        t->SampleRate = rate;
        t->NanoSeconds = System.Diagnostics.Stopwatch.GetTimestamp() * (1_000_000_000.0 / System.Diagnostics.Stopwatch.Frequency);
        t->PpqPosition = ppq;
        t->Tempo = Tempo;
        t->BarStartPosition = Math.Floor(ppq / barLength) * barLength;
        t->TimeSignatureNumerator = _timeSigNumerator;
        t->TimeSignatureDenominator = _timeSigDenominator;
        t->Flags = VstTimeInfoFlags.NanosecondsValid | VstTimeInfoFlags.PpqPositionValid | VstTimeInfoFlags.TempoValid
                   | VstTimeInfoFlags.BarsValid | VstTimeInfoFlags.TimeSignatureValid
                   | (IsTransportPlaying ? VstTimeInfoFlags.TransportPlaying : VstTimeInfoFlags.None);
        return (nint)t;
    }

    static nint CopyString(byte* dest, string value, int max)
    {
        if (dest == null) return 0;
        var bytes = Encoding.ASCII.GetBytes(value);
        var n = Math.Min(bytes.Length, max - 1);
        bytes.AsSpan(0, n).CopyTo(new Span<byte>(dest, n));
        dest[n] = 0;
        return 1;
    }

    /// <summary>プラグインが出したイベント (audioMasterProcessEvents) を受けて、MIDI だけを MidiOut に積む。テストからも呼べるよう internal にしてある。</summary>
    internal void ReceiveEvents(byte* ptr)
    {
        if (ptr == null) return;
        var events = (VstEvents*)ptr;
        for (int i = 0; i < events->Count && _midiOutCount < MaxEvents; i++)
        {
            var e = events->Events[i];
            if (e == null || e->Type != VstEventType.Midi) continue;
            var m = (VstMidiEvent*)e;
            _midiOut[_midiOutCount++] = new Vst2MidiOut(m->Offset, m->Data[0], m->Data[1], m->Data[2]);
        }
    }

    public void Dispose()
    {
        try
        {
            if (_effect != null)
            {
                Suspend();
                Dispatch(VstEffectOpcode.Destroy);
            }
        }
        finally
        {
            // 停止や破棄が失敗しても、表からの登録と DLL は手放す (残ると、プロセスの終わりまで到達できたまま読み込まれる)
            if (_effect != null)
            {
                s_instances.TryRemove((nint)_effect, out _);
                _effect = null;
            }
            _audioBuffers.Dispose();
            _eventBuffers.Dispose();
            NativeMemory.Free(_timeInfo);
            Marshal.FreeHGlobal(_directory);
            if (_module != 0) NativeLibrary.Free(_module);
        }
    }
}
