// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Runtime.InteropServices;
using Tumiki.Dx.Interop;

namespace Tumiki.Dx;

/// <summary>DX / DXi のパラメータ 1 つ (IMediaParamInfo)。</summary>
public sealed record DxParameterInfo(int Index, string Name, string Unit, DxParameterType Type, float Min, float Max, float Neutral, IReadOnlyList<string> EnumNames)
{
    /// <summary>実際の値を 0〜1 にする。</summary>
    public double Normalize(float value) => Max > Min ? Math.Clamp((value - Min) / (Max - Min), 0, 1) : 0;

    /// <summary>0〜1 を実際の値にする。整数・真偽・列挙は丸める。</summary>
    public float Denormalize(double normalized)
    {
        var v = Min + (float)(Math.Clamp(normalized, 0, 1) * (Max - Min));
        return Type == DxParameterType.Float ? v : MathF.Round(v);
    }

    /// <summary>画面に出す文字 (列挙は名前、ほかは値と単位)。</summary>
    public string Format(float value)
    {
        if (Type == DxParameterType.Enum && EnumNames.Count > 0)
        {
            var i = (int)MathF.Round(value - Min);
            if (i >= 0 && i < EnumNames.Count) return EnumNames[i];
        }
        if (Type == DxParameterType.Bool) return value >= 0.5f ? "On" : "Off";
        var text = Type == DxParameterType.Float ? value.ToString("0.###") : MathF.Round(value).ToString("0");
        return Unit.Length > 0 ? $"{text} {Unit}" : text;
    }
}

public enum DxParameterType
{
    Int,
    Float,
    Bool,
    Enum,
}

/// <summary>
/// DX / DXi のプラグイン 1 つ。DirectShow のフィルターのピンを自前のピンへ直接つなぎ、ブロックごとに同期して処理する。
/// DXi (IMfxSoftSynth を持つもの) には、MFX のホストサイトをつなぎ、ライブの MIDI を OnInput で、SysEx を OnEvents で渡す。
/// <para>
/// スレッド: 作る・つなぐ・止める・状態・パラメータは、作ったスレッド (画面スレッド) から呼ぶ。<see cref="Process"/> はオーディオスレッドから呼ぶ。
/// 両方が同時に走らないようにするのは、呼び出し側 (ノードの PluginControl) の役目。
/// </para>
/// </summary>
public sealed unsafe class DxPlugin : IDisposable
{
    /// <summary>1 回にプラグインへ渡す最大のフレーム数 (これより長いブロックは分けて渡す)。</summary>
    public const int MaxBlockFrames = 4096;

    /// <summary>1 ブロックに貯められる MIDI の数。</summary>
    public const int MidiCapacity = MfxDataQueue.Capacity;

    nint _unknown;
    nint _filter;
    nint _softSynth;
    nint _paramInfo;
    nint _params;
    nint _persist;
    nint _pluginInput;
    nint _pluginInputMem;
    readonly nint[] _pluginOutputs;

    readonly DxHostFilter _hostFilter = new();
    readonly DxHostGraph _graph = new();
    bool _joined;
    readonly DxSourcePin _source;
    readonly DxAllocator _allocator;
    DxRenderPin[] _renders = [];
    MfxHostSite? _site;
    MfxDataQueue? _queue;
    MfxBufferFactory? _factory;
    MfxEventQueue? _events;

    // 入出力のバッファ (ネイティブのメモリ。作るときに確保し、オーディオスレッドでは確保しない)。
    // _outputTable は受け側のピンに渡すポインターの表 (管理側の配列は GC で動きうるので、ネイティブに置く)
    readonly float*[] _inputBuffers = new float*[2];
    float*[] _outputBuffers = [];
    float** _outputTable;

    // 次の Process で渡す MIDI。短いメッセージと SysEx を、元の順のまま 1 本の列で持つ (SysExLength が 0 でなければ SysEx。
    // 本体は _sysexStore の SysExStart から)。DXi は呼ばれた順にイベントを有効にするので、順番を変えない。
    struct MidiItem
    {
        public int Offset;
        public uint Data;
        public int SysExStart;
        public int SysExLength;
    }

    /// <summary>1 ブロックに貯められる SysEx の本体の大きさ (バイト)。MidiBuffer の SysEx は 1 ブロック 8 KB・64 件までなので、足りる。</summary>
    public const int SysExCapacity = MfxBufferFactory.Capacity;

    readonly MidiItem[] _midi = new MidiItem[MidiCapacity];
    int _midiCount;
    byte* _sysexStore;
    int _sysexUsed;

    bool _connected;
    bool _running;
    bool _mfxConnected;
    bool _discontinuity = true;
    bool _silenceOnStart;
    long _position;
    bool _disposed;

    public DxPlugin(string path, Guid clsid)
    {
        Path = path;
        ClassId = clsid;
        _unknown = DxModule.Create(path, clsid, out var error);
        if (_unknown == 0) throw new InvalidOperationException(error ?? "プラグインを作れませんでした");
        try
        {
            _filter = Com.Query(_unknown, DxGuids.IID_IBaseFilter);
            if (_filter == 0) throw new InvalidOperationException("DirectX プラグインではありません (IBaseFilter がありません)");
            _softSynth = Com.Query(_unknown, DxGuids.IID_IMfxSoftSynth);
            _paramInfo = Com.Query(_unknown, DxGuids.IID_IMediaParamInfo);
            _params = Com.Query(_unknown, DxGuids.IID_IMediaParams);
            _persist = Com.Query(_unknown, DxGuids.IID_IPersistStream);

            var outputs = new List<nint>();
            var names = new List<string>();
            if (BaseFilterCalls.EnumPins(_filter, out var e) >= 0 && e != 0)
            {
                nint pin;
                while ((pin = EnumPinsCalls.Next(e)) != 0)
                {
                    var (name, direction) = PinCalls.Info(pin);
                    if (direction == PinDirection.Input && _pluginInput == 0)
                    {
                        _pluginInput = pin;
                        continue;
                    }
                    if (direction == PinDirection.Output)
                    {
                        outputs.Add(pin);
                        names.Add(name);
                        continue;
                    }
                    Com.Release(pin);
                }
                Com.Release(e);
            }
            if (outputs.Count == 0) throw new InvalidOperationException("出力のピンがありません");
            _pluginOutputs = [.. outputs];
            OutputPinNames = names;
            if (_pluginInput != 0) _pluginInputMem = Com.Query(_pluginInput, DxGuids.IID_IMemInputPin);

            _source = new DxSourcePin(_hostFilter);
            _allocator = new DxAllocator(MaxBlockFrames * 2 * sizeof(float));
            fixed (char* name = "Tumiki") BaseFilterCalls.JoinFilterGraph(_filter, _graph.Pointer(), name);
            _joined = true;

            for (var c = 0; c < 2; c++) _inputBuffers[c] = (float*)NativeMemory.AllocZeroed((nuint)(MaxBlockFrames * sizeof(float)));
            _outputBuffers = new float*[_pluginOutputs.Length * 2];
            _outputTable = (float**)NativeMemory.AllocZeroed((nuint)(_outputBuffers.Length * sizeof(float*)));
            for (var c = 0; c < _outputBuffers.Length; c++)
            {
                _outputBuffers[c] = (float*)NativeMemory.AllocZeroed((nuint)(MaxBlockFrames * sizeof(float)));
                _outputTable[c] = _outputBuffers[c];
            }
            Parameters = ReadParameters();
            PageClassIds = ReadPages();
        }
        catch
        {
            ReleaseInterfaces();
            throw;
        }
    }

    public string Path { get; }

    public Guid ClassId { get; }

    /// <summary>
    /// MFX (IMfxSoftSynth) を持つか。DXi は必ず持つが、テンポを知るために持つエフェクトもある (Cakewalk の Tempo Delay) ので、
    /// 音源かどうかは、登録 (HKCR\MfxSoftSynths) で決める。持っていれば、ホストサイトをつなぎ、MIDI を渡す。
    /// </summary>
    public bool HasMfx => _softSynth != 0;

    /// <summary>プラグインの出力ピンの名前。DXi は複数のことがある (出力ピンごとにステレオの出力にする)。</summary>
    public IReadOnlyList<string> OutputPinNames { get; }

    /// <summary>入力のチャンネル数 (つないだあと。DX は 2 か 1、DXi は無音を送るだけなので、外へは見せない)。</summary>
    public int InputChannels { get; private set; } = 2;

    public int SampleRate { get; private set; }

    public IReadOnlyList<DxParameterInfo> Parameters { get; }

    /// <summary>プロパティページの CLSID (ISpecifyPropertyPages)。</summary>
    public IReadOnlyList<Guid> PageClassIds { get; }

    public bool HasState => _persist != 0;

    /// <summary>プラグイン本体の IUnknown (プロパティページの SetObjects に渡す)。参照は増やさない。</summary>
    internal nint Unknown => _unknown;

    // ---- つなぐ・動かす・止める ----

    /// <summary>
    /// サンプルレートを決めて、ピンをつなぎ、動かす。同じレートでつながっていれば、動かすだけ。
    /// つなげなければ例外 (理由つき)。
    /// </summary>
    public void Activate(int sampleRate)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_connected && sampleRate == SampleRate)
        {
            Start();
            return;
        }
        Stop();
        DisconnectPins();
        SampleRate = sampleRate;
        ConnectPins();
        if (_softSynth != 0)
        {
            _site ??= new MfxHostSite();
            _queue ??= new MfxDataQueue();
            // SysEx 用 (OnEvents)。確保は、オーディオスレッドの外のここだけ
            _factory ??= new MfxBufferFactory();
            _events ??= new MfxEventQueue(_factory);
            if (_sysexStore == null) _sysexStore = (byte*)NativeMemory.AllocZeroed(SysExCapacity);
            _site.SampleRate = sampleRate;
            if (!_mfxConnected)
            {
                // プラグインは Connect の終わりに、渡された IUnknown を Release する (SDK の決まり) ので、先に参照を足しておく
                var hr = MfxSoftSynthCalls.Connect(_softSynth, _site.AddRefPointer());
                if (hr < 0) throw new InvalidOperationException($"DXi を MFX につなげませんでした (0x{hr:X8})");
                _mfxConnected = true;
            }
        }
        Start();
    }

    void ConnectPins()
    {
        // 途中で失敗しても、DisconnectPins で外せるように、先に印を立てる
        _connected = true;
        if (_pluginInput != 0 && _pluginInputMem != 0) ConnectInput();

        _renders = new DxRenderPin[_pluginOutputs.Length];
        for (var i = 0; i < _pluginOutputs.Length; i++)
        {
            _renders[i] = new DxRenderPin(_hostFilter, _allocator, $"In{i + 1}", SampleRate);
            var hr = ConnectOutput(i);
            // 2 本目以降の出力ピンがつながらなくても、1 本目が使えれば動かす (そのピンは無音)
            if (hr < 0 && i == 0) throw new InvalidOperationException($"出力のピンをつなげませんでした (0x{hr:X8})");
        }

        // プラグインが頼んできたつなぎ直しを行う (本物のグラフと同じく、接続の手順のあとで)。何度も頼まれ続けたら諦める
        for (var round = 0; round < 4; round++)
        {
            var pins = _graph.TakeReconnects();
            if (pins.Count == 0) break;
            foreach (var pin in pins)
            {
                try
                {
                    Reconnect(pin);
                }
                finally
                {
                    Com.Release(pin);
                }
            }
        }
        _allocator.CommitCore();
    }

    /// <summary>入力: 送り側のピンから、プラグインの入力ピンへ (ステレオ、だめならモノラル)。</summary>
    void ConnectInput()
    {
        var ok = false;
        foreach (var channels in new[] { 2, 1 })
        {
            foreach (var sub in new[] { DxGuids.MEDIASUBTYPE_PCM, DxGuids.MEDIASUBTYPE_IEEE_FLOAT })
            {
                var mt = DxMediaTypes.CreateFloat(SampleRate, channels, sub);
                try
                {
                    if (PinCalls.ReceiveConnection(_pluginInput, _source.Pointer(), &mt) < 0) continue;
                    _source.SetConnection(_pluginInput, mt);
                    InputChannels = channels;
                    ok = true;
                    break;
                }
                finally
                {
                    DxMediaTypes.Free(ref mt);
                }
            }
            if (ok) break;
        }
        if (!ok) throw new InvalidOperationException($"入力のピンをつなげませんでした ({SampleRate} Hz の 32bit float を受けません)");

        AllocatorProperties req;
        if (MemInputPinCalls.GetAllocatorRequirements(_pluginInputMem, &req) >= 0) _allocator.Request(req);
        var notified = MemInputPinCalls.NotifyAllocator(_pluginInputMem, _allocator.Pointer(), false);
        if (notified < 0) throw new InvalidOperationException($"入力のピンにアロケーターを渡せませんでした (0x{notified:X8})");
    }

    /// <summary>出力: プラグインの出力ピンから、受け側のピンへ (入力と同じチャンネル数を先に試す)。</summary>
    int ConnectOutput(int index)
    {
        var lastHr = HResult.E_FAIL;
        foreach (var channels in InputChannels == 1 ? new[] { 1, 2 } : new[] { 2, 1 })
        {
            foreach (var sub in new[] { DxGuids.MEDIASUBTYPE_PCM, DxGuids.MEDIASUBTYPE_IEEE_FLOAT })
            {
                var mt = DxMediaTypes.CreateFloat(SampleRate, channels, sub);
                try
                {
                    lastHr = PinCalls.Connect(_pluginOutputs[index], _renders[index].Pointer(), &mt);
                    if (lastHr >= 0) return lastHr;
                }
                finally
                {
                    DxMediaTypes.Free(ref mt);
                }
            }
        }
        return lastHr;
    }

    /// <summary>頼まれたピンを、外してつなぎ直す (同じ手順で、メディアタイプとアロケーターを決め直す)。</summary>
    void Reconnect(nint pin)
    {
        if (pin == _pluginInput || (_pluginInput != 0 && Com.Query(pin, DxGuids.IID_IPin) is var q && Same(q, _pluginInput)))
        {
            PinCalls.Disconnect(_pluginInput);
            _source.ClearConnection();
            ConnectInput();
            return;
        }
        for (var i = 0; i < _pluginOutputs.Length; i++)
        {
            if (pin != _pluginOutputs[i]) continue;
            PinCalls.Disconnect(_pluginOutputs[i]);
            _renders[i].ClearConnection();
            ConnectOutput(i);
            return;
        }
    }

    /// <summary>2 つのポインターが同じオブジェクトか (IUnknown で比べる)。a の参照は手放す。</summary>
    static bool Same(nint a, nint b)
    {
        if (a == 0) return false;
        var ua = Com.Query(a, DxGuids.IID_IUnknown);
        var ub = Com.Query(b, DxGuids.IID_IUnknown);
        var same = ua != 0 && ua == ub;
        Com.Clear(ref ua);
        Com.Clear(ref ub);
        Com.Release(a);
        return same;
    }

    void DisconnectPins()
    {
        if (!_connected) return;
        foreach (var pin in _pluginOutputs) PinCalls.Disconnect(pin);
        foreach (var r in _renders) r.ClearConnection();
        if (_pluginInput != 0) PinCalls.Disconnect(_pluginInput);
        _source.ClearConnection();
        foreach (var r in _renders) r.Dispose();
        _renders = [];
        _connected = false;
    }

    /// <summary>止めたあとで、もう一度動かす。</summary>
    public void Start()
    {
        if (_running || !_connected) return;
        if (_mfxConnected) MfxSoftSynthCalls.OnStart(_softSynth, 0);
        _allocator.CommitCore();
        var paused = BaseFilterCalls.Pause(_filter);
        var run = BaseFilterCalls.Run(_filter, 0);
        LastStartResult = (paused, run);
        if (_pluginInput != 0) PinCalls.NewSegment(_pluginInput, 0, long.MaxValue, 1.0);
        _position = 0;
        _discontinuity = true;
        ClearMidi();
        // 止めたあとで動かし直すときは、OnStop で声を消さない音源のために、全チャンネルへ
        // サステインの解除・オールノートオフ・オールサウンドオフを送る (ほかの形式のプラグインと同じ。最初のブロックで渡る)
        if (_silenceOnStart && _mfxConnected)
        {
            for (var channel = 0; channel < 16; channel++)
            {
                QueueMidi(0, (byte)(0xB0 | channel), 64, 0);
                QueueMidi(0, (byte)(0xB0 | channel), 123, 0);
                QueueMidi(0, (byte)(0xB0 | channel), 120, 0);
            }
        }
        _silenceOnStart = false;
        _running = true;
    }

    /// <summary>止める (DXi は OnStop で鳴っている声を消す。消さないものには、動かし直すときに CC を送る)。</summary>
    public void Stop()
    {
        if (!_running) return;
        _running = false;
        if (_mfxConnected) MfxSoftSynthCalls.OnStop(_softSynth, 0);
        BaseFilterCalls.Stop(_filter);
        ClearMidi();
        _silenceOnStart = true;
    }

    public bool IsRunning => _running;

    /// <summary>最後に失敗した処理の HRESULT (診断用。0 なら失敗なし)。</summary>
    public int LastProcessError { get; private set; }

    /// <summary>動かしたときの HRESULT (Pause, Run)。診断用。</summary>
    public (int Pause, int Run) LastStartResult { get; private set; }

    // ---- 処理 (オーディオスレッド) ----

    /// <summary>次の <see cref="Process"/> で渡す MIDI (3 バイトまで)。offset はブロックの先頭からのフレーム。貯めきれなければ false。</summary>
    public bool QueueMidi(int offset, byte status, byte data1, byte data2)
    {
        if (_softSynth == 0 || _midiCount >= _midi.Length) return false;
        _midi[_midiCount++] = new MidiItem { Offset = Math.Max(0, offset), Data = (uint)(status | (data1 << 8) | (data2 << 16)) };
        return true;
    }

    /// <summary>
    /// 次の <see cref="Process"/> で渡す SysEx (F0 から F7 まで。本体は写す)。短いメッセージとの順番は、呼んだ順のまま。
    /// 貯めきれなければ false (捨てる)。MFX では、SysEx は OnInput (3 バイトまで) ではなく OnEvents で渡す。
    /// </summary>
    public bool QueueSysEx(int offset, ReadOnlySpan<byte> data)
    {
        if (_softSynth == 0 || _sysexStore == null || data.Length == 0 || _midiCount >= _midi.Length || _sysexUsed + data.Length > SysExCapacity) return false;
        data.CopyTo(new Span<byte>(_sysexStore + _sysexUsed, data.Length));
        _midi[_midiCount++] = new MidiItem { Offset = Math.Max(0, offset), SysExStart = _sysexUsed, SysExLength = data.Length };
        _sysexUsed += data.Length;
        return true;
    }

    void ClearMidi()
    {
        _midiCount = 0;
        _sysexUsed = 0;
    }

    /// <summary>入力のバッファ (チャンネル 0 と 1。<see cref="MaxBlockFrames"/> フレーム)。<see cref="Process"/> の前に書く。</summary>
    public Span<float> GetInputBuffer(int channel) => new(_inputBuffers[Math.Clamp(channel, 0, 1)], MaxBlockFrames);

    /// <summary>出力のバッファ (出力ピン p の L が 2p、R が 2p+1)。<see cref="Process"/> のあとで読む。</summary>
    public Span<float> GetOutputBuffer(int index) => new(_outputBuffers[index], MaxBlockFrames);

    /// <summary>出力のバッファの数 (出力ピンの数 × 2)。</summary>
    public int OutputBufferCount => _outputBuffers.Length;

    /// <summary>
    /// 1 ブロック (<see cref="MaxBlockFrames"/> 以下) を処理する。inputChannels は入力のバッファに書いたチャンネル数
    /// (0 なら無音を送る。DXi はこれ)。tempo と拍子 (分子・分母) は MFX の表に使う。失敗したブロックは無音にして、false を返す。
    /// </summary>
    public bool Process(int frames, int inputChannels, double tempo, int timeSigNumerator = 4, int timeSigDenominator = 4)
    {
        frames = Math.Min(frames, MaxBlockFrames);
        if (!_running || _pluginInputMem == 0 || frames <= 0)
        {
            SilenceOutputs(0, Math.Max(0, frames));
            ClearMidi();
            return false;
        }

        // MIDI を渡す。テンポは、変換の前に更新する (DXi が tick をサンプルに戻すときのテンポと、そろえるため)
        if (_site != null)
        {
            _site.Tempo = tempo;
            _site.SetTimeSignature(timeSigNumerator, timeSigDenominator);
            if (_midiCount > 0) DeliverMidi(frames);
        }
        ClearMidi();

        var sample = _allocator.Lend();
        if (sample == null)
        {
            SilenceOutputs(0, frames);
            return false;
        }
        var channels = InputChannels;
        var data = (float*)sample.Data;
        if (inputChannels <= 0)
        {
            NativeMemory.Clear(data, (nuint)(frames * channels * sizeof(float)));
        }
        else
        {
            for (var c = 0; c < channels; c++)
            {
                // ステレオを受けるプラグインにモノラルの入力しかなければ、同じ音を両方へ
                var src = _inputBuffers[Math.Min(c, Math.Min(inputChannels, 2) - 1)];
                for (var i = 0; i < frames; i++) data[i * channels + c] = src[i];
            }
        }
        var start = _position * 10_000_000 / SampleRate;
        var end = (_position + frames) * 10_000_000 / SampleRate;
        sample.SetInfo(frames * channels * sizeof(float), start, end, _discontinuity);

        for (var i = 0; i < _renders.Length; i++) _renders[i].BeginBlock(_outputTable + i * 2, 2, frames);
        var hr = MemInputPinCalls.Receive(_pluginInputMem, sample.Pointer());
        Com.Release(sample.Pointer());
        for (var i = 0; i < _renders.Length; i++)
        {
            var written = _renders[i].Written;
            if (written < frames)
            {
                new Span<float>(_outputBuffers[i * 2] + written, frames - written).Clear();
                new Span<float>(_outputBuffers[i * 2 + 1] + written, frames - written).Clear();
            }
            _renders[i].BeginBlock(null, 0, 0);
        }
        _position += frames;
        _discontinuity = false;
        if (hr < 0)
        {
            LastProcessError = hr;
            SilenceOutputs(0, frames);
        }
        return hr >= 0;
    }

    /// <summary>
    /// 貯めた MIDI を、元の順に、同じ種類が続く間ずつ DXi へ渡す。
    /// 短いメッセージは OnInput (ブロックの先頭からのずれを tick で。DXi は、いまの時計に足して置く)。
    /// SysEx は OnEvents (OnStart からの tick。DXi は、その時刻を、処理済みのサンプル数の時計の窓に照らして有効にする。
    /// 時刻は切り上げる)。
    /// </summary>
    void DeliverMidi(int frames)
    {
        var site = _site!;
        var i = 0;
        while (i < _midiCount)
        {
            if (_midi[i].SysExLength == 0)
            {
                var queue = _queue!;
                queue.Clear();
                for (; i < _midiCount && _midi[i].SysExLength == 0; i++)
                    queue.Push((int)site.SamplesToTicks(_midi[i].Offset), _midi[i].Data);
                MfxSoftSynthCalls.OnInput(_softSynth, 0, queue.Pointer());
                continue;
            }

            var events = _events!;
            events.Clear();
            _factory!.Reset();
            for (; i < _midiCount && _midi[i].SysExLength != 0 && events.Count < MfxEventQueue.Capacity; i++)
            {
                var item = _midi[i];
                if (!_factory.TryAdd(new ReadOnlySpan<byte>(_sysexStore + item.SysExStart, item.SysExLength), out var handle)) continue;
                events.AddSysEx(ToTicks(site.SamplesToTicksCeiling(_position + item.Offset)), handle);
            }
            if (events.Count > 0)
                MfxSoftSynthCalls.OnEvents(_softSynth, ToTicks(site.SamplesToTicks(_position)), ToTicks(site.SamplesToTicksCeiling(_position + frames)), 0, events.Pointer());
        }
    }
    static int ToTicks(long ticks) => (int)Math.Clamp(ticks, 0, int.MaxValue);

    void SilenceOutputs(int offset, int frames)
    {
        foreach (var p in _outputBuffers) new Span<float>(p + offset, frames).Clear();
    }

    // ---- パラメータ ----

    IReadOnlyList<DxParameterInfo> ReadParameters()
    {
        if (_paramInfo == 0 || MediaParamCalls.GetParamCount(_paramInfo, out var count) < 0) return [];
        var list = new List<DxParameterInfo>();
        for (uint i = 0; i < Math.Min(count, 4096u); i++)
        {
            MpParamInfo info;
            if (MediaParamCalls.GetParamInfo(_paramInfo, i, &info) < 0) continue;
            var name = new string(info.Label).TrimEnd('\0');
            var unit = new string(info.UnitText).TrimEnd('\0');
            var enums = new List<string>();
            if (MediaParamCalls.GetParamText(_paramInfo, i, out var text) >= 0 && text != 0)
            {
                // "名前\0単位\0列挙1\0列挙2\0...\0\0" の並び
                var parts = ReadMultiString(text);
                Native.CoTaskMemFree(text);
                if (parts.Count > 0 && parts[0].Length > 0) name = parts[0];
                if (parts.Count > 1 && parts[1].Length > 0) unit = parts[1];
                if (info.Type == MpType.Enum) enums.AddRange(parts.Skip(2));
            }
            var type = info.Type switch
            {
                MpType.Float => DxParameterType.Float,
                MpType.Bool => DxParameterType.Bool,
                MpType.Enum => DxParameterType.Enum,
                _ => DxParameterType.Int,
            };
            list.Add(new DxParameterInfo((int)i, name.Length > 0 ? name : $"Param {i}", unit, type, info.MinValue, info.MaxValue, info.NeutralValue, enums));
        }
        return list;
    }

    static List<string> ReadMultiString(nint p)
    {
        var list = new List<string>();
        var c = (char*)p;
        for (var guard = 0; guard < 256; guard++)
        {
            var s = new string(c);
            if (s.Length == 0 && list.Count >= 2) break;
            list.Add(s);
            c += s.Length + 1;
        }
        return list;
    }

    public bool TryGetParameter(int index, out float value)
    {
        value = 0;
        return _params != 0 && MediaParamCalls.GetParam(_params, (uint)index, out value) >= 0;
    }

    public bool SetParameter(int index, float value) => _params != 0 && MediaParamCalls.SetParam(_params, (uint)index, value) >= 0;

    // ---- 状態 (IPersistStream) ----

    /// <summary>状態のバイト列。書き出せなければ null。</summary>
    public byte[]? SaveState()
    {
        if (_persist == 0) return null;
        if (Native.CreateStreamOnHGlobal(0, 1, out var stream) < 0) return null;
        try
        {
            if (PersistStreamCalls.Save(_persist, stream, false) < 0) return null;
            var length = StreamCalls.Position(stream);
            if (Native.GetHGlobalFromStream(stream, out var hGlobal) < 0) return null;
            var p = Native.GlobalLock(hGlobal);
            if (p == 0) return null;
            try
            {
                return new ReadOnlySpan<byte>((void*)p, (int)Math.Min(length, (long)Native.GlobalSize(hGlobal))).ToArray();
            }
            finally
            {
                Native.GlobalUnlock(hGlobal);
            }
        }
        finally
        {
            Com.Release(stream);
        }
    }

    /// <summary>状態を読み込む。失敗したら例外。</summary>
    public void LoadState(ReadOnlySpan<byte> data)
    {
        if (_persist == 0) throw new InvalidOperationException("このプラグインは状態の読み込みに対応していません");
        if (Native.CreateStreamOnHGlobal(0, 1, out var stream) < 0) throw new InvalidOperationException("ストリームを作れませんでした");
        try
        {
            fixed (byte* p = data)
            {
                if (data.Length > 0) StreamCalls.Write(stream, p, (uint)data.Length);
            }
            StreamCalls.Seek(stream, 0, 0);
            var hr = PersistStreamCalls.Load(_persist, stream);
            if (hr < 0) throw new InvalidOperationException($"状態を読み込めませんでした (0x{hr:X8})");
        }
        finally
        {
            Com.Release(stream);
        }
    }

    // ---- プロパティページ ----

    IReadOnlyList<Guid> ReadPages()
    {
        var specify = Com.Query(_unknown, DxGuids.IID_ISpecifyPropertyPages);
        if (specify == 0) return [];
        try
        {
            CaUuid pages;
            if (PropertyPageCalls.GetPages(specify, &pages) < 0) return [];
            var list = new List<Guid>();
            for (var i = 0; i < pages.Count; i++) list.Add(((Guid*)pages.Elements)[i]);
            if (pages.Elements != 0) Native.CoTaskMemFree(pages.Elements);
            return list;
        }
        finally
        {
            Com.Release(specify);
        }
    }

    /// <summary>プロパティページの窓を作る (画面スレッド)。ページがなければ null。</summary>
    public DxPropertyPage? CreatePropertyPage(int index = 0)
    {
        if (index < 0 || index >= PageClassIds.Count) return null;
        return DxPropertyPage.Create(this, PageClassIds[index]);
    }

    // ---- 後始末 ----

    void ReleaseInterfaces()
    {
        Com.Clear(ref _pluginInputMem);
        Com.Clear(ref _pluginInput);
        if (_pluginOutputs != null)
        {
            for (var i = 0; i < _pluginOutputs.Length; i++) Com.Clear(ref _pluginOutputs[i]);
        }
        Com.Clear(ref _softSynth);
        Com.Clear(ref _paramInfo);
        Com.Clear(ref _params);
        Com.Clear(ref _persist);
        Com.Clear(ref _filter);
        Com.Clear(ref _unknown);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try
        {
            Stop();
            DisconnectPins();
            if (_mfxConnected) MfxSoftSynthCalls.Disconnect(_softSynth);
            _mfxConnected = false;
            if (_joined && _filter != 0) BaseFilterCalls.JoinFilterGraph(_filter, 0, null);
            _joined = false;
        }
        finally
        {
            ReleaseInterfaces();
            // プラグインが手放したあとで、自前のオブジェクトを解放する
            _source.Dispose();
            _hostFilter.Dispose();
            _graph.Dispose();
            _allocator.Dispose();
            _site?.Dispose();
            _queue?.Dispose();
            _events?.Dispose();
            _factory?.Dispose();
            NativeMemory.Free(_sysexStore);
            _sysexStore = null;
            foreach (var p in _inputBuffers) NativeMemory.Free(p);
            foreach (var p in _outputBuffers) NativeMemory.Free(p);
            NativeMemory.Free(_outputTable);
            _outputTable = null;
            _outputBuffers = [];
        }
    }
}
