// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using Tumiki.Audio.Engine;
using Tumiki.Core.Devices;
using Tumiki.Audio.Nodes;
using Tumiki.Audio.Resources;

namespace Tumiki.Audio.Devices;

/// <summary>ノードが必要とするデバイスの一覧。</summary>
public sealed class DeviceRequirements
{
    public HashSet<AudioDeviceRef> AudioOutputs { get; } = new(AudioDeviceRefComparer.Instance);

    public HashSet<AudioDeviceRef> AudioInputs { get; } = new(AudioDeviceRefComparer.Instance);

    public HashSet<MidiDeviceRef> MidiInputs { get; } = new(MidiDeviceRefComparer.Instance);

    public HashSet<MidiDeviceRef> MidiOutputs { get; } = new(MidiDeviceRefComparer.Instance);

    /// <summary>
    /// 低遅延で受ける MIDI 入力 (MidiInputs にも入れること)。同じデバイスを安定で使うノードがあっても、低遅延にする (キューは 1 つなので)。
    /// 開き直さずに切り替えられるので、デバイスの組み合わせ (開き直しの判定) には含めない。
    /// </summary>
    public HashSet<MidiDeviceRef> LowLatencyMidiInputs { get; } = new(MidiDeviceRefComparer.Instance);
}

/// <summary>デバイスの状態 (画面に表示する)。</summary>
public sealed record DeviceStatus(string Device, string? Error);

/// <summary>
/// 開いているデバイスの集まり。ブロックの前に入力を取り出し、ブロックの後に出力を送る (IBlockHook)。
/// マスターデバイスのコールバックがエンジンを回す。
/// </summary>
public sealed partial class DeviceSet : IBlockHook, IDisposable
{
    readonly AudioEngine _engine;
    readonly Dictionary<(AudioApi, string), OpenAudioDevice> _audio = [];
    readonly Dictionary<(MidiApi, string), MidiInputDevice> _midiIn = [];
    readonly Dictionary<(MidiApi, string), MidiOutputDevice> _midiOut = [];
    readonly List<DeviceStatus> _openErrors = [];
    OutputBus[] _outputBuses = [];
    InputBus[] _inputBuses = [];
    MidiInputDevice[] _midiInputs = [];
    MidiOutputDevice[] _midiOutputs = [];
    OpenAudioDevice _master = null!;
    MidiRenderClock _midiClock = null!;
    long _renderedFrames;
    bool _midiClockStarted;
    bool _midiClockRebased;

    DeviceSet(AudioEngine engine) => _engine = engine;

    public int SampleRate { get; private set; }

    public string? Warning { get; private set; }

    /// <summary>エンジンのブロックの長さ。ASIO がマスターなら、ドライバのバッファの長さになる。</summary>
    public int BlockSize { get; private set; }

    public AudioDeviceRef MasterRef => _master.Ref;

    public string? MasterSampleFormat => _master.OutputSampleFormat;
    public RecordingMasterSettings RecordingMaster { get; private set; } = new(48000, AudioBitDepth.Float32, AudioDitherMode.Auto);

    public AudioOutputCapabilities GetOutputCapabilities(AudioDeviceRef? device, IEnumerable<int> sampleRates)
    {
        if (device?.Api == AudioApi.Asio)
        {
            if (_audio.TryGetValue(Key(device), out var opened) && opened is AsioOpenDevice asio)
                return asio.GetOutputCapabilities(sampleRates);
            if (_audio.Values.Any(openedDevice => openedDevice is AsioOpenDevice))
                return new([], SampleRate, Strings.Devices_AsioBusy);
        }
        return AudioOutputCapabilities.Query(device, sampleRates);
    }

    /// <summary>
    /// デバイスを開く。マスターデバイスを開けなければ例外を投げる。それ以外のデバイスを開けなければ、
    /// その旨を Statuses に記録して続ける (そのデバイスにつながるノードは無音になる)。
    /// </summary>
    public static DeviceSet Open(AudioSettings settings, AudioDeviceRef master, DeviceRequirements requirements, AudioEngine engine)
        => Open(settings, master, requirements, engine, (device, context, ensureAvailable) => new PlayerOutputDevice(device, context, ensureAvailable));

    internal static DeviceSet Open(AudioSettings settings, AudioDeviceRef master, DeviceRequirements requirements, AudioEngine engine,
        Func<AudioDeviceRef, DeviceOpenContext, Action<int>?, OpenAudioDevice> openOutput)
    {
        var set = new DeviceSet(engine);
        try
        {
            set.OpenAll(settings, master, requirements, openOutput);
            return set;
        }
        catch
        {
            set.Dispose();
            throw;
        }
    }

    public void ConfigureDiagnostics(Tumiki.Audio.Diagnostics.AudioDiagnostics diagnostics)
    {
        foreach (var device in _audio.Values) device.ConfigureDiagnostics(diagnostics, SampleRate);
        foreach (var midi in _midiInputs)
            midi.Diagnostics = diagnostics.Register(midi, string.Format(Strings.Diag_SourceMidiInput, midi.Ref.Name, midi.Ref.Api), SampleRate);
        foreach (var midi in _midiOutputs)
            midi.Diagnostics = diagnostics.Register(midi, string.Format(Strings.Diag_SourceMidiOutput, midi.Ref.Name, midi.Ref.Api), SampleRate);
    }

    public int MidiDelayFrames => _midiClock.DelayFrames;

    /// <summary>MIDI 入力 (安定) が音になるまでの遅れのおおよそ (ミリ秒)。安定の MIDI 入力デバイスがなければ null。</summary>
    public double? MidiInputLatencyMilliseconds =>
        _midiInputs.Any(m => !m.LowLatency) ? 1000.0 * _midiClock.LatencyFrames / SampleRate : null;

    /// <summary>
    /// 低遅延の MIDI 入力が音になるまでの遅れの範囲 (ミリ秒)。低遅延の入力がないか、測り終わっていなければ null。
    /// </summary>
    public (double Min, double Max)? MidiInputLowLatencyRangeMilliseconds
    {
        get
        {
            if (!_midiInputs.Any(m => m.LowLatency)) return null;
            var max = _midiClock.LowLatencyMaxFrames;
            if (max <= 0) return null;
            return (1000.0 * Math.Min(_midiClock.LowLatencyMinFrames, max) / SampleRate, 1000.0 * max / SampleRate);
        }
    }

    /// <summary>MIDI 入力ごとに、低遅延で受けるかを決める。動作中でも、デバイスを開き直さずに変えられる。</summary>
    public void ApplyMidiInputTiming(IReadOnlySet<MidiDeviceRef> lowLatency)
    {
        foreach (var m in _midiIn.Values) m.LowLatency = lowLatency.Contains(m.Ref);
    }

    static AsioOpenDevice OpenSecondaryAsio(AudioDeviceRef r, DeviceOpenContext ctx, bool needInput)
    {
        var asio = new AsioOpenDevice(r, ctx, needInput, needOutput: true);
        asio.ConfigureOutput(null, ctx.MaxLatencyFrames);
        return asio;
    }

    void TryOpen(AudioDeviceRef r, Func<OpenAudioDevice> open)
    {
        try { _audio[Key(r)] = open(); }
        catch (Exception ex) { _openErrors.Add(new DeviceStatus(r.ToString(), ex.Message)); }
    }

    static (AudioApi, string) Key(AudioDeviceRef r) => (r.Api, r.Id);

    public OutputBus? GetOutputBus(AudioDeviceRef r) => _audio.TryGetValue(Key(r), out var d) ? d.Output : null;

    public InputBus? GetInputBus(AudioDeviceRef r) => _audio.TryGetValue(Key(r), out var d) ? d.Input : null;

    public string? GetOutputDither(AudioDeviceRef? device)
    {
        device ??= MasterRef;
        return _audio.TryGetValue(Key(device), out var opened) && opened.Error == null ? opened.OutputDither : null;
    }

    public DeviceAudioFormat? GetAudioFormat(AudioDeviceRef? device, bool isOutput)
    {
        device ??= isOutput ? MasterRef : null;
        if (device == null || !_audio.TryGetValue(Key(device), out var opened) || opened.Error != null) return null;
        return isOutput ? opened.OutputFormat : opened.InputFormat;
    }

    /// <summary>デバイスの状態の説明 (エラーではないもの)。開いていなければ null。</summary>
    public string? GetInfo(AudioDeviceRef r) => _audio.TryGetValue(Key(r), out var d) ? d.Info : null;

    public MidiBuffer? GetMidiInput(MidiDeviceRef r) => _midiIn.TryGetValue((r.Api, r.Id), out var d) ? d.Block : null;

    /// <summary>すべての MIDI 出力に、予約を捨てて音を止める CC を送らせる (パニック)。</summary>
    public void RequestMidiPanic()
    {
        foreach (var m in _midiOutputs) m.RequestPanic();
    }

    public MidiBuffer? GetMidiOutput(MidiDeviceRef r) =>_midiOut.TryGetValue((r.Api, r.Id), out var d) ? d.Block : null;

    internal MidiOutputDevice? GetMidiOutputDevice(MidiDeviceRef r) => _midiOut.GetValueOrDefault((r.Api, r.Id));

    public IReadOnlyList<DeviceStatus> Statuses =>
    [
        .. _openErrors,
        .. _audio.Values.Where(d => d.Error != null).Select(d => new DeviceStatus(d.Ref.ToString(), d.Error)),
        .. _midiOut.Values.Where(d => d.Error != null).Select(d => new DeviceStatus(d.Ref.ToString(), d.Error)),
    ];

    /// <summary>入力 → マスター以外の出力 → マスターの順に動かし始める。</summary>
    public void Start()
    {
        _renderedFrames = 0;
        _midiClockStarted = false;
        _midiClockRebased = false;
        foreach (var m in _midiInputs) m.Start();
        foreach (var m in _midiOutputs) m.Start();
        foreach (var d in _audio.Values.Where(d => d.Output == null)) d.Start();
        foreach (var d in _audio.Values.Where(d => d.Output != null && d != _master)) d.Start();
        _master.Start();
    }

    /// <summary>マスターの出力が frames だけたまるまでエンジンを回す (マスターのコールバックのスレッド)。</summary>
    void EnsureMasterAvailable(int frames)
    {
        var ring = _master.Output!.Ring;
        var guard = frames / BlockSize + 2;
        var start = System.Diagnostics.Stopwatch.GetTimestamp();
        while (ring.AvailableFrames < frames && guard-- > 0) _engine.ProcessBlock(BlockSize, SampleRate);
        // 処理時間超過は、このコールバックで求められた長さに間に合ったかで決める (1 ブロック単位では誤報になる)。
        _engine.ObserveCallback(System.Diagnostics.Stopwatch.GetTimestamp() - start, frames, SampleRate);
    }

    /// <summary>
    /// マスターのデバイスが、1 回分の読み込み (デバイスへ渡すバッファ) を終えた (マスターのコールバックのスレッド)。
    /// 最初の 1 回だけ、MIDI の時計の基準を、いまの時刻 (= デバイスが鳴り始める時刻) に置き直す (<see cref="MidiRenderClock.Rebase"/>)。
    /// </summary>
    void OnMasterReadCompleted()
    {
        if (_midiClockRebased || !_midiClockStarted) return;
        _midiClock.Rebase(System.Diagnostics.Stopwatch.GetTimestamp());
        _midiClockRebased = true;
    }

    public void BeginBlock(int frames, long startTimestamp)
    {
        if (!_midiClockStarted)
        {
            _midiClock.Start(startTimestamp);
            _midiClockStarted = true;
        }
        // 実際の先読みを測って、MIDI 入力の遅れと出力の送信時刻を合わせる (取り出しの前に)。
        _midiClock.Observe(_renderedFrames, frames, startTimestamp);
        foreach (var bus in _inputBuses) bus.Pull(frames);
        foreach (var bus in _outputBuses) bus.BeginBlock(frames);
        foreach (var m in _midiInputs) m.Drain(frames, _renderedFrames, _midiClock);
        foreach (var m in _midiOutputs) m.Block.Clear();
    }

    public void ApplyOutputGain(float from, float to, int frames)
    {
        foreach (var bus in _outputBuses) bus.ApplyGain(from, to, frames);
    }

    public void EndBlock(int frames)
    {
        foreach (var bus in _outputBuses) bus.Commit(frames);
        foreach (var m in _midiOutputs) m.Flush(_renderedFrames, _midiClock);
        _renderedFrames += frames;
    }

    public void Dispose()
    {
        // デバイスの停止待ちの間にも未来のMIDIが発音しないよう、予約送信を先に止める。
        foreach (var m in _midiOutputs) m.Stop();
        // マスターを先に止めて、エンジンが回らないようにする
        if (_master != null) SafeDispose(_master);
        foreach (var d in _audio.Values.Where(d => d != _master)) SafeDispose(d);
        foreach (var m in _midiIn.Values) SafeDispose(m);
        foreach (var m in _midiOut.Values) SafeDispose(m);
        _audio.Clear();
        _midiIn.Clear();
        _midiOut.Clear();
    }

    static void SafeDispose(IDisposable d)
    {
        try { d.Dispose(); } catch { }
    }
}

internal sealed class AudioDeviceRefComparer : IEqualityComparer<AudioDeviceRef>
{
    public static readonly AudioDeviceRefComparer Instance = new();
    public bool Equals(AudioDeviceRef? x, AudioDeviceRef? y) => x?.Api == y?.Api && x?.Id == y?.Id;
    public int GetHashCode(AudioDeviceRef obj) => HashCode.Combine(obj.Api, obj.Id);
}

internal sealed class MidiDeviceRefComparer : IEqualityComparer<MidiDeviceRef>
{
    public static readonly MidiDeviceRefComparer Instance = new();
    public bool Equals(MidiDeviceRef? x, MidiDeviceRef? y) => x?.Api == y?.Api && x?.Id == y?.Id;
    public int GetHashCode(MidiDeviceRef obj) => HashCode.Combine(obj.Api, obj.Id);
}
