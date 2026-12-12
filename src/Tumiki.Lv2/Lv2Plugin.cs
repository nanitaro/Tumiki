// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Tumiki.Lv2.Interop;

namespace Tumiki.Lv2;

/// <summary>
/// LV2 プラグイン 1 インスタンス。サンプルレートは作るときに決まり、変えられない (変えるときは作り直す)。
/// スレッドの決まり: 作る・動かす・状態・画面は同じスレッド (アプリでは画面スレッド) から、Process はオーディオスレッドから呼ぶ。
/// 状態の読み書き、Reset、RunIdle は、オーディオの処理を止めた状態で呼ぶこと (止めるのは呼ぶ側)。
/// オーディオスレッドではメモリを確保しない。
/// </summary>
public sealed unsafe partial class Lv2Plugin : IDisposable, IThreadPoolWorkItem
{
    /// <summary>atom のポートのバッファの大きさ (プラグインがもっと大きいものを求めれば、それに従う)。</summary>
    const int SequenceCapacity = 64 * 1024;

    const int MaxMidiOut = 2048;

    [ThreadStatic] static bool t_audio;

    internal static bool IsAudioThread => t_audio;

    readonly Lv2Module? _module;
    readonly NativeArena _arena = new();
    GCHandle _self;
    Lv2Descriptor* _descriptor;
    void* _handle;

    readonly float* _controls;
    readonly nint[] _audio;
    readonly SequenceBuffer?[] _sequences;
    readonly int[] _atomInputs;
    readonly int[] _atomOutputs;
    readonly int[] _timeInputs;
    readonly int _latencyPort;
    // patch のメッセージと、画面からのメッセージの既定の宛先 (なければ -1)
    readonly int _messagePort;

    // 画面 → オーディオ (番号はポート、中身は atom)、オーディオ → 画面
    readonly MessageRing _toPlugin;
    readonly MessageRing _toUi;
    readonly byte* _pluginScratch;
    volatile bool _uiOpen;

    readonly Lv2Parameter[] _properties;
    readonly double[] _propertyValues;
    readonly Dictionary<uint, int> _propertyIndex = [];
    volatile bool _requestProperties;

    readonly (int Offset, nint Data, int Size)[] _midiOut = new (int, nint, int)[MaxMidiOut];
    int _midiOutCount;

    (double Tempo, bool Playing, int Numerator, int Denominator, long Samples, double Ppq)? _transport;
    (double Tempo, bool Playing, int Numerator, int Denominator, long Samples, double Ppq)? _sentTransport;

    int _latency;
    long _lastProcessTicks = long.MinValue / 2;
    bool _active;
    bool _disposed;

    public Lv2PluginInfo Info { get; }

    public double SampleRate { get; }

    public int MaxFrames { get; }

    public IReadOnlyList<Lv2PortInfo> AudioInputs { get; }

    public IReadOnlyList<Lv2PortInfo> AudioOutputs { get; }

    public IReadOnlyList<Lv2PortInfo> MidiInputs { get; }

    public IReadOnlyList<Lv2PortInfo> MidiOutputs { get; }

    /// <summary>変えられる値の一覧 (隠すように書かれたものは除く)。</summary>
    public IReadOnlyList<Lv2Parameter> Parameters { get; }

    public int LatencySamples => Volatile.Read(ref _latency);

    /// <summary>遅延が変わった (スレッドプールから)。</summary>
    public event EventHandler? LatencyChanged;

    /// <summary>プラグインが出したログ (オーディオスレッドで出たものは捨てる。ほかの任意のスレッドから)。</summary>
    public Action<Lv2LogLevel, string>? Log { get; }

    /// <summary>プラグインを読み込んで作り、動かし始める。</summary>
    public static Lv2Plugin Load(string bundlePath, string pluginUri, double sampleRate, int maxFrames, Action<Lv2LogLevel, string>? log = null)
    {
        var bundle = Lv2Bundle.Load(bundlePath, pluginUri);
        if (bundle.Plugins is not [var info, ..])
            throw new InvalidDataException(bundle.Failures is [var failure, ..] ? failure.Error : $"LV2 のプラグイン「{pluginUri}」が見つかりません: {bundlePath}");
        CheckSupport(info);
        var module = Lv2Module.Load(info.BinaryPath);
        // 作れなかったときの片付けは、コンストラクターの中で行う
        var plugin = new Lv2Plugin(info, module, null, sampleRate, maxFrames, log);
        try
        {
            if (info.HasDefaultState) plugin.ApplyState(Lv2Presets.ReadDefaultState(bundle, info.Uri));
            // 遅延は、一度動かすまで分からない
            plugin.RunIdle();
            return plugin;
        }
        catch
        {
            plugin.Dispose();
            throw;
        }
    }

    /// <summary>必要とされた機能とポートを、ホストが用意できるかを確かめる。だめなら、理由を付けて例外にする。</summary>
    internal static void CheckSupport(Lv2PluginInfo info)
    {
        if (info.RequiredFeatures.Where(f => !Lv2Features.SupportedByPlugin(f)).ToList() is { Count: > 0 } missing)
            throw new NotSupportedException($"プラグインが必要とする LV2 の機能に対応していません: {string.Join("、", missing)}");
        if (info.Ports.FirstOrDefault(p => p.Type == Lv2PortType.Unknown && !p.IsOptional) is { } port)
            throw new NotSupportedException($"対応していない種類のポートがあります: {port.Name}");
    }

    /// <param name="descriptor">テスト用: DLL を読み込まずに使う記述子。null なら module から探す。</param>
    internal Lv2Plugin(Lv2PluginInfo info, Lv2Module? module, Lv2Descriptor* descriptor, double sampleRate, int maxFrames, Action<Lv2LogLevel, string>? log = null)
    {
        Info = info;
        _module = module;
        Log = log;
        SampleRate = sampleRate;
        MaxFrames = Math.Max(1, maxFrames);
        _self = GCHandle.Alloc(this);

        var ports = info.Ports;
        _audio = new nint[ports.Count];
        _sequences = new SequenceBuffer?[ports.Count];
        _controls = (float*)_arena.Allocate(Math.Max(1, ports.Count) * sizeof(float));
        AudioInputs = [.. ports.Where(p => p is { Type: Lv2PortType.Audio, IsInput: true })];
        AudioOutputs = [.. ports.Where(p => p is { Type: Lv2PortType.Audio, IsInput: false })];
        MidiInputs = [.. ports.Where(p => p is { SupportsMidi: true, IsInput: true, IsSequence: true })];
        MidiOutputs = [.. ports.Where(p => p is { SupportsMidi: true, IsInput: false, IsSequence: true })];
        _atomInputs = [.. ports.Where(p => p is { Type: Lv2PortType.Atom, IsInput: true }).Select(p => p.Index)];
        _atomOutputs = [.. ports.Where(p => p is { Type: Lv2PortType.Atom, IsInput: false }).Select(p => p.Index)];
        _timeInputs = [.. ports.Where(p => p is { SupportsTime: true, IsInput: true }).Select(p => p.Index)];
        _latencyPort = ports.FirstOrDefault(p => p.ReportsLatency)?.Index ?? -1;
        _messagePort = (ports.FirstOrDefault(p => p is { SupportsPatch: true, IsInput: true })
            ?? ports.FirstOrDefault(p => p is { Type: Lv2PortType.Atom, IsInput: true, Designation: Lv2Uris.Control }))?.Index
            ?? (_atomInputs.Length > 0 ? _atomInputs[0] : -1);

        var largest = SequenceCapacity;
        foreach (var port in ports)
        {
            switch (port.Type)
            {
                case Lv2PortType.Atom:
                    var capacity = Math.Max(SequenceCapacity, port.MinimumSize);
                    largest = Math.Max(largest, capacity);
                    _sequences[port.Index] = new SequenceBuffer(capacity, port.IsInput);
                    break;
                case Lv2PortType.Audio or Lv2PortType.Cv:
                    _audio[port.Index] = (nint)_arena.Allocate(MaxFrames * sizeof(float));
                    // CV はつなげないので、入力には既定の値を流し続ける
                    if (port is { Type: Lv2PortType.Cv, IsInput: true }) new Span<float>((void*)_audio[port.Index], MaxFrames).Fill((float)port.Value.Default);
                    break;
            }
        }
        _toPlugin = new MessageRing(largest * 4);
        _toUi = new MessageRing(largest * 4);
        _pluginScratch = (byte*)_arena.Allocate(_toPlugin.MaxMessage);

        var writable = info.Properties.Where(p => p.IsWritable).ToList();
        _properties = [.. writable.Select((p, i) => new Lv2Parameter(p.Uri, p.Name, p.Value, sampleRate, -1, i, Lv2Urid.Map(p.Uri), Lv2Urid.Map(p.Range)))];
        _propertyValues = [.. _properties.Select(p => p.Info.Default)];
        foreach (var p in _properties) _propertyIndex[p.Property] = p.PropertyIndex;
        _requestProperties = _properties.Length > 0;

        var controls = ports.Where(p => p is { Type: Lv2PortType.Control, IsInput: true })
            .Select(p => (Port: p, Parameter: new Lv2Parameter(p.Symbol, p.Name, p.Value, sampleRate, p.Index, -1, 0, 0))).ToList();
        foreach (var (port, parameter) in controls)
        {
            _controls[port.Index] = port.Designation switch
            {
                Lv2Uris.Enabled => 1,
                Lv2Uris.FreeWheeling => 0,
                _ => (float)parameter.Info.Default,
            };
        }
        Parameters = [.. controls.Where(c => !c.Port.IsHidden).Select(c => c.Parameter), .. _properties];

        try
        {
            var features = BuildFeatures();
            var bundle = _arena.Text(info.BundlePath + Path.DirectorySeparatorChar);
            _descriptor = descriptor != null ? descriptor : _module!.FindPlugin(info.Uri, bundle, features);
            if (_descriptor == null) throw new InvalidDataException($"DLL の中に、プラグイン「{info.Uri}」がありません: {info.BinaryPath}");
            _handle = _descriptor->Instantiate(_descriptor, sampleRate, bundle, features);
            if (_handle == null) throw new InvalidOperationException($"LV2 のプラグインを作れませんでした: {info.Name}");
            QueryInterfaces();
            foreach (var port in ports) _descriptor->ConnectPort(_handle, (uint)port.Index, PortData(port));
            Activate();
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    void* PortData(Lv2PortInfo port) => port.Type switch
    {
        Lv2PortType.Audio or Lv2PortType.Cv => (void*)_audio[port.Index],
        Lv2PortType.Control => _controls + port.Index,
        Lv2PortType.Atom => _sequences[port.Index]!.Sequence,
        _ => null,
    };

    void* ExtensionData(string uri)
    {
        if (_descriptor->ExtensionData == null) return null;
        return _descriptor->ExtensionData(_arena.Text(uri));
    }

    void Activate()
    {
        if (_active) return;
        if (_descriptor->Activate != null) _descriptor->Activate(_handle);
        _active = true;
        _sentTransport = null;
    }

    void Deactivate()
    {
        if (!_active) return;
        _active = false;
        if (_descriptor->Deactivate != null) _descriptor->Deactivate(_handle);
    }

    /// <summary>止めて動かし直す。鳴っている声と、残響などの中身が消える (LV2 の activate の決まり。値は変わらない)。</summary>
    public void Reset()
    {
        if (_handle == null) return;
        Deactivate();
        foreach (var index in _atomInputs) _sequences[index]!.Begin();
        Activate();
    }

    // ---- 処理 (オーディオスレッド) ----

    /// <summary>AudioInputs の index 番目のバッファ。</summary>
    public Span<float> GetInputBuffer(int index) => new((void*)_audio[AudioInputs[index].Index], MaxFrames);

    public Span<float> GetOutputBuffer(int index) => new((void*)_audio[AudioOutputs[index].Index], MaxFrames);

    /// <summary>次の Process に渡す MIDI (F0 から F7 までの SysEx も) を積む。port は MidiInputs の番号。</summary>
    public bool EnqueueMidi(int port, int offset, ReadOnlySpan<byte> data)
    {
        if ((uint)port >= (uint)MidiInputs.Count || data.IsEmpty) return false;
        fixed (byte* p = data) return _sequences[MidiInputs[port].Index]!.Add(offset, Urids.MidiEvent, p, data.Length);
    }

    /// <summary>短い MIDI メッセージを積む。LV2 の MIDI イベントは、ちょうどの長さにする決まりなので、余分なバイトを付けない。</summary>
    public bool EnqueueMidi(int port, int offset, byte status, byte data1, byte data2)
    {
        ReadOnlySpan<byte> message = [status, (byte)(data1 & 0x7F), (byte)(data2 & 0x7F)];
        var length = status switch
        {
            >= 0xC0 and < 0xE0 or 0xF1 or 0xF3 => 2,
            >= 0xF4 => 1,
            _ => 3,
        };
        return EnqueueMidi(port, offset, message[..length]);
    }

    /// <summary>次の Process に渡す時間情報 (テンポは 1 分あたりの 4 分音符の数)。</summary>
    public void SetTransport(double tempo, bool playing, int numerator, int denominator, long samples, double ppq) =>
        _transport = (tempo, playing, numerator, denominator, samples, ppq);

    /// <summary>値を変える (オーディオスレッドから)。value はプラグインの単位。</summary>
    public void EnqueueParameter(int offset, Lv2Parameter parameter, double value)
    {
        if (!double.IsFinite(value)) return;
        if (parameter.PortIndex >= 0)
        {
            Volatile.Write(ref _controls[parameter.PortIndex], (float)value);
            return;
        }
        if (_messagePort < 0) return;
        Span<byte> body = stackalloc byte[96];
        var length = WriteSet(body, parameter, value);
        fixed (byte* p = body) _sequences[_messagePort]!.Add(offset, Urids.Object, p, length);
        Volatile.Write(ref _propertyValues[parameter.PropertyIndex], value);
    }

    static int WriteSet(Span<byte> body, Lv2Parameter parameter, double value)
    {
        var writer = new ObjectWriter(body, Urids.PatchSet);
        writer.Add(Urids.PatchProperty, Urids.Urid, parameter.Property);
        if (parameter.Range == Urids.Float) writer.Add(Urids.PatchValue, Urids.Float, (float)value);
        else if (parameter.Range == Urids.Double) writer.Add(Urids.PatchValue, Urids.Double, value);
        else if (parameter.Range == Urids.Long) writer.Add(Urids.PatchValue, Urids.Long, (long)Math.Round(value));
        else if (parameter.Range == Urids.Bool) writer.Add(Urids.PatchValue, Urids.Bool, value > 0 ? 1 : 0);
        else writer.Add(Urids.PatchValue, Urids.Int, (int)Math.Round(Math.Clamp(value, int.MinValue, int.MaxValue)));
        return writer.Length;
    }

    /// <summary>1 ブロックを処理する。frames は MaxFrames 以下。入力は GetInputBuffer に入れておき、出力は GetOutputBuffer から読む。</summary>
    public bool Process(int frames)
    {
        if (_handle == null || !_active || frames < 0 || frames > MaxFrames) return false;
        var previous = t_audio;
        t_audio = true;
        try
        {
            DrainToPlugin();
            if (_requestProperties && _messagePort >= 0)
            {
                _requestProperties = false;
                Span<byte> body = stackalloc byte[8];
                var writer = new ObjectWriter(body, Urids.PatchGet);
                fixed (byte* p = body) _sequences[_messagePort]!.Add(0, Urids.Object, p, writer.Length);
            }
            AddTransport();
            foreach (var index in _atomInputs) _sequences[index]!.Build(Info.Ports[index].IsSequence);
            foreach (var index in _atomOutputs) _sequences[index]!.PrepareOutput();
            for (int i = 0; i < AudioOutputs.Count; i++) GetOutputBuffer(i)[..frames].Clear();

            _descriptor->Run(_handle, (uint)frames);
            DeliverWorkResponses();

            _midiOutCount = 0;
            foreach (var index in _atomOutputs) CollectOutput(index, frames);
            foreach (var index in _atomInputs) _sequences[index]!.Begin();
            UpdateLatency();
            Volatile.Write(ref _lastProcessTicks, Environment.TickCount64);
            return true;
        }
        finally
        {
            t_audio = previous;
        }
    }

    void DrainToPlugin()
    {
        while (_toPlugin.TryRead(_pluginScratch, out var port, out var size))
        {
            var atom = (Lv2Atom*)_pluginScratch;
            if (port < _sequences.Length && _sequences[port] is { } sequence && size >= sizeof(Lv2Atom) && atom->Size <= size - sizeof(Lv2Atom))
                sequence.Add(0, atom->Type, atom + 1, (int)atom->Size);
        }
    }

    /// <summary>
    /// 時間情報を time:Position で渡す。再生中はブロックごとに、止まっている間は変わったときだけ。
    /// beatsPerMinute は 4 分音符のテンポ。LV2 の文書では拍の単位が決まっていないが、JUCE と DPF (多くのプラグインの元) がそう扱う。
    /// </summary>
    void AddTransport()
    {
        if (_timeInputs.Length == 0 || _transport is not { } t || !t.Playing && _sentTransport == t) return;
        _sentTransport = t;
        var beatsPerQuarter = t.Denominator / 4.0;
        var beat = t.Ppq * beatsPerQuarter;
        var bar = Math.Floor(beat / Math.Max(1, t.Numerator));
        Span<byte> body = stackalloc byte[256];
        var writer = new ObjectWriter(body, Urids.TimePosition);
        writer.Add(Urids.TimeFrame, Urids.Long, t.Samples);
        writer.Add(Urids.TimeSpeed, Urids.Float, t.Playing ? 1f : 0f);
        writer.Add(Urids.TimeBar, Urids.Long, (long)bar);
        writer.Add(Urids.TimeBarBeat, Urids.Float, (float)(beat - bar * t.Numerator));
        writer.Add(Urids.TimeBeat, Urids.Double, beat);
        writer.Add(Urids.TimeBeatUnit, Urids.Int, t.Denominator);
        writer.Add(Urids.TimeBeatsPerBar, Urids.Float, (float)t.Numerator);
        writer.Add(Urids.TimeBeatsPerMinute, Urids.Float, (float)t.Tempo);
        fixed (byte* p = body)
            foreach (var index in _timeInputs) _sequences[index]!.Add(0, Urids.Object, p, writer.Length);
    }

    void CollectOutput(int index, int frames)
    {
        var sequence = _sequences[index]!;
        var isMidi = MidiOutputs.Count > 0 && MidiOutputs[0].Index == index;
        for (var e = sequence.First(); e != null; e = sequence.Next(e))
        {
            if (e->Body.Type == Urids.MidiEvent)
            {
                if (isMidi && e->Body.Size > 0 && _midiOutCount < _midiOut.Length)
                    _midiOut[_midiOutCount++] = ((int)Math.Clamp(e->Frames, 0, Math.Max(0, frames - 1)), (nint)(e + 1), (int)e->Body.Size);
            }
            else if (e->Body.Type == Urids.Object || e->Body.Type == Urids.Blank || e->Body.Type == Urids.Resource) ReadPatch((byte*)(e + 1), e->Body.Size);
            if (_uiOpen) _toUi.TryWrite((uint)index, &e->Body, e->Body.Size + (uint)sizeof(Lv2Atom));
        }
    }

    /// <summary>直前の Process でプラグインが出した MIDI の数 (最初の MIDI 出力のポートだけ)。</summary>
    public int MidiOutCount => _midiOutCount;

    /// <summary>index 番目の MIDI。中身は、次の Process まで使える。</summary>
    public ReadOnlySpan<byte> GetMidiOut(int index, out int offset)
    {
        var (o, data, size) = _midiOut[index];
        offset = o;
        return new ReadOnlySpan<byte>((void*)data, size);
    }

    /// <summary>プラグインが知らせてきたパラメータの値 (patch:Set と patch:Put) を覚える。</summary>
    void ReadPatch(byte* body, uint size)
    {
        if (_properties.Length == 0 || size < sizeof(Lv2AtomObjectBody)) return;
        var otype = ((Lv2AtomObjectBody*)body)->Otype;
        if (otype == Urids.PatchSet)
        {
            uint property = 0;
            Lv2Atom* value = null;
            for (var p = FirstProperty(body, size); p != null; p = NextProperty(body, size, p))
            {
                if (p->Key == Urids.PatchProperty && p->Value.Type == Urids.Urid && p->Value.Size >= 4) property = *(uint*)(p + 1);
                else if (p->Key == Urids.PatchValue) value = &p->Value;
            }
            if (value != null) StoreProperty(property, value);
        }
        else if (otype == Urids.PatchPut)
        {
            for (var p = FirstProperty(body, size); p != null; p = NextProperty(body, size, p))
            {
                if (p->Key != Urids.PatchBody || p->Value.Size < sizeof(Lv2AtomObjectBody)) continue;
                var inner = (byte*)(p + 1);
                for (var q = FirstProperty(inner, p->Value.Size); q != null; q = NextProperty(inner, p->Value.Size, q)) StoreProperty(q->Key, &q->Value);
            }
        }
    }

    void StoreProperty(uint property, Lv2Atom* value)
    {
        if (!_propertyIndex.TryGetValue(property, out var index)) return;
        var data = value + 1;
        double number;
        if (value->Type == Urids.Float && value->Size >= 4) number = *(float*)data;
        else if (value->Type == Urids.Double && value->Size >= 8) number = *(double*)data;
        else if ((value->Type == Urids.Int || value->Type == Urids.Bool) && value->Size >= 4) number = *(int*)data;
        else if (value->Type == Urids.Long && value->Size >= 8) number = *(long*)data;
        else return;
        if (double.IsFinite(number)) Volatile.Write(ref _propertyValues[index], number);
    }

    static Lv2AtomPropertyBody* FirstProperty(byte* body, uint size) => CheckProperty(body, size, body + sizeof(Lv2AtomObjectBody));

    static Lv2AtomPropertyBody* NextProperty(byte* body, uint size, Lv2AtomPropertyBody* p) =>
        CheckProperty(body, size, (byte*)(p + 1) + (((long)p->Value.Size + 7) & ~7L));

    static Lv2AtomPropertyBody* CheckProperty(byte* body, uint size, byte* position)
    {
        var offset = position - body;
        if (offset + sizeof(Lv2AtomPropertyBody) > size) return null;
        var p = (Lv2AtomPropertyBody*)position;
        return p->Value.Size <= size - offset - sizeof(Lv2AtomPropertyBody) ? p : null;
    }

    void UpdateLatency()
    {
        if (_latencyPort < 0) return;
        var value = _controls[_latencyPort];
        var latency = float.IsFinite(value) ? (int)Math.Clamp(value, 0, 10_000_000) : 0;
        if (latency == _latency) return;
        Volatile.Write(ref _latency, latency);
        // 遅延補償のやり直しは、オーディオスレッドの外で (自分自身を渡すので、メモリを確保しない)
        ThreadPool.UnsafeQueueUserWorkItem(this, preferLocal: false);
    }

    void IThreadPoolWorkItem.Execute()
    {
        if (!_disposed) LatencyChanged?.Invoke(this, EventArgs.Empty);
    }

    // ---- 画面スレッドから ----

    /// <summary>直近 (0.2 秒以内) に Process を呼んだか。</summary>
    public bool ProcessedRecently => Environment.TickCount64 - Volatile.Read(ref _lastProcessTicks) < 200;

    /// <summary>プラグインへ渡すメッセージ (画面の操作、patch の値) が残っているか。</summary>
    public bool HasPendingMessages => !_toPlugin.IsEmpty || _requestProperties && _messagePort >= 0;

    /// <summary>
    /// 長さ 0 で動かす (LV2 の決まりで、値と遅延を更新するために認められている)。エンジンが止まっている間に、メッセージを渡すのに使う。
    /// オーディオの処理を止めた状態で呼ぶ。
    /// </summary>
    public void RunIdle()
    {
        var ticks = _lastProcessTicks;
        Process(0);
        Volatile.Write(ref _lastProcessTicks, ticks);
    }

    public double GetValue(Lv2Parameter parameter) =>
        parameter.PortIndex >= 0 ? Volatile.Read(ref _controls[parameter.PortIndex]) : Volatile.Read(ref _propertyValues[parameter.PropertyIndex]);

    /// <summary>値を変える。制御ポートはすぐに、patch のパラメータは次の Process で渡る。</summary>
    public void SetValue(Lv2Parameter parameter, double value)
    {
        if (!double.IsFinite(value)) return;
        if (parameter.PortIndex >= 0)
        {
            Volatile.Write(ref _controls[parameter.PortIndex], (float)value);
            return;
        }
        if (_messagePort < 0) return;
        Span<byte> message = stackalloc byte[sizeof(Lv2Atom) + 96];
        var length = WriteSet(message[sizeof(Lv2Atom)..], parameter, value);
        MemoryMarshal.Write(message, new Lv2Atom { Size = (uint)length, Type = Urids.Object });
        fixed (byte* p = message)
            if (SendToPlugin((uint)_messagePort, p, (uint)(sizeof(Lv2Atom) + length))) Volatile.Write(ref _propertyValues[parameter.PropertyIndex], value);
    }

    // ---- programs 拡張 (KXStudio) ----

    Lv2ProgramsInterface* _programs;

    /// <summary>プラグインに内蔵のプログラムの一覧 (programs 拡張を持つものだけ)。</summary>
    public IReadOnlyList<(uint Bank, uint Program, string Name)> GetPrograms()
    {
        var list = new List<(uint, uint, string)>();
        if (_handle == null || _programs == null || _programs->GetProgram == null) return list;
        for (uint i = 0; i < 16384; i++)
        {
            var p = _programs->GetProgram(_handle, i);
            if (p == null) break;
            list.Add((p->Bank, p->Program, NativeText.Read(p->Name)));
        }
        return list;
    }

    /// <summary>プログラムを切り替える (オーディオの処理を止めた状態で)。プラグインは、制御ポートの値も書き換えてよい決まり。</summary>
    public void SelectProgram(uint bank, uint program)
    {
        if (_handle == null || _programs == null || _programs->SelectProgram == null) return;
        _programs->SelectProgram(_handle, bank, program);
        _ui?.SelectProgram(bank, program);
    }

    // ---- 片付け ----

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { CloseUi(); } catch { }
        if (!StopWorker())
        {
            // プラグインの裏の仕事が終わらない。使っている最中のメモリや DLL を手放すとプロセスごと落ちるので、残したままにする
            Log?.Invoke(Lv2LogLevel.Error, "裏の処理が終わらないため、プラグインを破棄できませんでした");
            return;
        }
        try
        {
            if (_handle != null)
            {
                try { Deactivate(); } catch { }
                var handle = _handle;
                _handle = null;
                if (_descriptor->Cleanup != null) _descriptor->Cleanup(handle);
            }
        }
        finally
        {
            // 破棄に失敗しても、メモリと DLL は手放す
            _uiModule?.Dispose();
            _module?.Dispose();
            foreach (var sequence in _sequences) sequence?.Dispose();
            _toPlugin.Dispose();
            _toUi.Dispose();
            _workRequests?.Dispose();
            _workResponses?.Dispose();
            _arena.Dispose();
            if (_self.IsAllocated) _self.Free();
        }
    }
}
