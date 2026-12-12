// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using Tumiki.Audio.Nodes;
using Tumiki.Core.Graph;
using Tumiki.Core.Plugins;
using Tumiki.Dx;
using Tumiki.Dx.Interop;
using Tumiki.Plugins;
using Tumiki.Plugins.Scanning;
using DxCom = Tumiki.Dx.Interop.Com;

namespace Tumiki.Tests;

/// <summary>DirectX プラグインのホストの、プラグインの要らない部分 (構造体の大きさ、時間の変換、登録の読み取り、自前の COM オブジェクト)。</summary>
public unsafe class DxAbiTests
{
    [Fact]
    public void 構造体の大きさと位置がWindowsのx64の定義と合う()
    {
        Assert.True(Environment.Is64BitProcess);
        Assert.Equal(88, sizeof(AmMediaType));
        Assert.Equal(64, (int)Marshal.OffsetOf<AmMediaType>(nameof(AmMediaType.Unk)));
        Assert.Equal(72, (int)Marshal.OffsetOf<AmMediaType>(nameof(AmMediaType.FormatSize)));
        Assert.Equal(80, (int)Marshal.OffsetOf<AmMediaType>(nameof(AmMediaType.Format)));
        Assert.Equal(18, sizeof(WaveFormatEx));
        Assert.Equal(16, sizeof(AllocatorProperties));
        Assert.Equal(272, sizeof(PinInfo));
        Assert.Equal(264, sizeof(FilterInfo));
        Assert.Equal(16, sizeof(CaUuid));
        Assert.Equal(48, sizeof(PropPageInfo));
        Assert.Equal(16, (int)Marshal.OffsetOf<PropPageInfo>(nameof(PropPageInfo.Width)));
        Assert.Equal(40, (int)Marshal.OffsetOf<PropPageInfo>(nameof(PropPageInfo.HelpContext)));
        Assert.Equal(148, sizeof(MpParamInfo));
        Assert.Equal(16, sizeof(MfxTime));
        Assert.Equal(8, sizeof(MfxData));
        // MfxEvent (1 バイト詰め): 10 バイトの先頭 + 共用体。共用体は、ノートの 7 バイトと、ハンドル (MFX_HBUFFER はポインターの幅) の大きい方
        Assert.Equal(18, MfxEventLayout.Size);
        Assert.Equal(10, MfxEventLayout.Payload);
    }

    [Fact]
    public void SysExの時刻は切り上げ_戻した値が元のサンプル位置を下回らない()
    {
        // 四捨五入だと、約 12 サンプル手前にずれて、DXi の時計の窓より前に落ち、有効にならないまま残る
        using var site = new MfxHostSite { SampleRate = 48000, Tempo = 120 };
        foreach (var tempo in new[] { 120.0, 93.7, 240, 33.3 })
        {
            site.Tempo = tempo;
            for (long samples = 0; samples < 200_000; samples += 37)
                Assert.True(site.TicksToSamples(site.SamplesToTicksCeiling(samples)) >= samples, $"テンポ {tempo}、{samples} サンプル");
        }
        site.Tempo = 120;
        Assert.Equal(0, site.SamplesToTicksCeiling(0));
        Assert.Equal(1, site.SamplesToTicksCeiling(1));
        Assert.Equal(1, site.SamplesToTicksCeiling(25));
        Assert.Equal(2, site.SamplesToTicksCeiling(26));
        // 四捨五入は、24 サンプルで 1 tick に上がるが、12 サンプルでは 0 に落ちる (これが窓の前に落ちる原因)
        Assert.Equal(0, site.SamplesToTicks(12));
    }

    [Fact]
    public void SysExのバッファと列は_COMから読め_本体はF0からF7のまま()
    {
        using var factory = new MfxBufferFactory();
        using var queue = new MfxEventQueue(factory);
        byte[] gmOn = [0xF0, 0x7E, 0x7F, 0x09, 0x01, 0xF7];
        byte[] gsReset = [0xF0, 0x41, 0x10, 0x42, 0x12, 0x40, 0x00, 0x7F, 0x00, 0x41, 0xF7];
        Assert.True(factory.TryAdd(gmOn, out var h1));
        Assert.True(factory.TryAdd(gsReset, out var h2));
        Assert.True(queue.AddSysEx(1920, h1));
        Assert.True(queue.AddSysEx(1925, h2));

        var q = queue.Pointer();
        int count;
        Assert.Equal(HResult.S_OK, ((delegate* unmanaged[Stdcall]<nint, int*, int>)DxCom.Method(q, 4))(q, &count));
        Assert.Equal(2, count);

        // GetAt: 時刻・種類 (Sysx = 8)・ハンドル
        var e = stackalloc byte[MfxEventLayout.Size];
        Assert.Equal(HResult.S_OK, ((delegate* unmanaged[Stdcall]<nint, int, byte*, int>)DxCom.Method(q, 5))(q, 1, e));
        Assert.Equal(1925, *(int*)(e + MfxEventLayout.Time));
        Assert.Equal(MfxEventLayout.Sysx, *(int*)(e + MfxEventLayout.Type));
        var handle = *(nint*)(e + MfxEventLayout.Payload);
        Assert.Equal(h2, handle);
        Assert.Equal(HResult.E_INVALIDARG, ((delegate* unmanaged[Stdcall]<nint, int, byte*, int>)DxCom.Method(q, 5))(q, 2, e));
        // 読み取り専用 (Add は断る)
        Assert.Equal(HResult.E_FAIL, ((delegate* unmanaged[Stdcall]<nint, byte*, int>)DxCom.Method(q, 3))(q, e));

        // GetBufferFactory → GetPointer で、本体を F0 から F7 まで読む
        nint factoryPtr;
        Assert.Equal(HResult.S_OK, ((delegate* unmanaged[Stdcall]<nint, nint*, int>)DxCom.Method(q, 6))(q, &factoryPtr));
        void* data;
        uint length;
        Assert.Equal(HResult.S_OK, ((delegate* unmanaged[Stdcall]<nint, nint, void**, uint*, int>)DxCom.Method(factoryPtr, 5))(factoryPtr, handle, &data, &length));
        Assert.Equal(gsReset, new ReadOnlySpan<byte>(data, (int)length).ToArray());
        // でたらめなハンドルは断る
        Assert.Equal(HResult.E_INVALIDARG, ((delegate* unmanaged[Stdcall]<nint, nint, void**, uint*, int>)DxCom.Method(factoryPtr, 5))(factoryPtr, 12345, &data, &length));
        DxCom.Release(factoryPtr);

        // 呼び出しごとに返す (Reset)。返したあとの古いハンドルは、使えない
        factory.Reset();
        queue.Clear();
        Assert.Equal(HResult.E_INVALIDARG, ((delegate* unmanaged[Stdcall]<nint, nint, void**, uint*, int>)DxCom.Method(factory.Pointer(), 5))(factory.Pointer(), h1, &data, &length));
        // 領域がいっぱいなら断る (大きすぎるものも)
        Assert.False(factory.TryAdd(new byte[MfxBufferFactory.Capacity + 1], out _));
        for (var i = 0; i < MfxEventQueue.Capacity; i++) Assert.True(queue.AddSysEx(0, h1));
        Assert.False(queue.AddSysEx(0, h1));
    }

    [Theory]
    [InlineData(4, 4, 3840, 960, 4, 2)]
    [InlineData(3, 4, 2880, 960, 3, 2)]
    [InlineData(6, 8, 2880, 480, 6, 3)]
    [InlineData(2, 2, 3840, 1920, 2, 1)]
    [InlineData(7, 16, 1680, 240, 7, 4)]
    public void 拍子に従って_小節と拍の長さが決まり_MeterMapにも出る(int numerator, int denominator, int barTicks, int beatTicks, int top, int beatValue)
    {
        using var site = new MfxHostSite();
        site.SetTimeSignature(numerator, denominator);
        Assert.Equal((numerator, denominator), (site.TimeSigNumerator, site.TimeSigDenominator));

        // 1 小節の先頭 (2 小節目の 1 拍目) と、次の拍の位置を、COM 経由の小節:拍:tick で確かめる
        var m = site.Pointer(2);
        int measure, beat, tick;
        Assert.Equal(HResult.S_OK, ((delegate* unmanaged[Stdcall]<nint, int, int*, int*, int*, int>)DxCom.Method(m, 3))(m, barTicks, &measure, &beat, &tick));
        Assert.Equal((2, 1, 0), (measure, beat, tick));
        Assert.Equal(HResult.S_OK, ((delegate* unmanaged[Stdcall]<nint, int, int*, int*, int*, int>)DxCom.Method(m, 3))(m, barTicks + beatTicks + 5, &measure, &beat, &tick));
        Assert.Equal((2, 2, 5), (measure, beat, tick));
        Assert.Equal(barTicks + beatTicks + 5, ((delegate* unmanaged[Stdcall]<nint, int, int, int, int>)DxCom.Method(m, 4))(m, 2, 2, 5));

        // GetMeterAt: 分子と、EBeatValue (分母 = 1 << beatValue)
        int meterMeasure, meterTop, meterBottom;
        Assert.Equal(HResult.S_OK, ((delegate* unmanaged[Stdcall]<nint, int, int*, int*, int*, int>)DxCom.Method(m, 7))(m, 0, &meterMeasure, &meterTop, &meterBottom));
        Assert.Equal((1, top, beatValue), (meterMeasure, meterTop, meterBottom));
    }

    [Fact]
    public void 拍子の範囲外の値は丸める()
    {
        using var site = new MfxHostSite();
        site.SetTimeSignature(0, 3);   // 分子は 1 以上、分母は 3 → 4
        Assert.Equal((1, 4), (site.TimeSigNumerator, site.TimeSigDenominator));
        site.SetTimeSignature(99, 100); // 分子は 32 まで、分母は 32 まで
        Assert.Equal((32, 32), (site.TimeSigNumerator, site.TimeSigDenominator));
        site.SetTimeSignature(5, 0);    // 分母は 1 以上
        Assert.Equal((5, 1), (site.TimeSigNumerator, site.TimeSigDenominator));
    }

    [Fact]
    public void MFXの時間の変換は_テンポとサンプルレートに従う()
    {
        using var site = new MfxHostSite { SampleRate = 48000, Tempo = 120 };
        // 120 BPM・960 PPQ では 1 秒が 1920 tick、48 kHz では 1 tick が 25 サンプル
        Assert.Equal(1920, site.SamplesToTicks(48000));
        Assert.Equal(25, site.TicksToSamples(1));
        Assert.Equal(4, site.SamplesToTicks(100));

        var t = new MfxTime { Format = MfxTimeFormat.Ticks, Ticks = 960 };
        Assert.Equal(HResult.S_OK, site.Convert(&t, MfxTimeFormat.Samples));
        Assert.Equal(MfxTimeFormat.Samples, t.Format);
        Assert.Equal(24000, t.Samples);
        Assert.Equal(HResult.S_OK, site.Convert(&t, MfxTimeFormat.Seconds));
        Assert.Equal(0.5, t.Seconds, 9);
        Assert.Equal(HResult.S_OK, site.Convert(&t, MfxTimeFormat.Ticks));
        Assert.Equal(960, t.Ticks);

        // 小節:拍:tick は 4/4 で、1 から数える (5 拍目 = 2 小節目の 1 拍目)
        t = new MfxTime { Format = MfxTimeFormat.Ticks, Ticks = 960 * 4 + 10 };
        Assert.Equal(HResult.S_OK, site.Convert(&t, MfxTimeFormat.Mbt));
        var p = (byte*)&t + 8;
        Assert.Equal(2, *(int*)p);
        Assert.Equal(1, *(short*)(p + 4));
        Assert.Equal(10, *(short*)(p + 6));

        // テンポを倍にすると、同じサンプル数で tick が倍
        site.Tempo = 240;
        Assert.Equal(3840, site.SamplesToTicks(48000));
        // NaN や 0 は捨てる
        site.Tempo = double.NaN;
        site.Tempo = 0;
        Assert.Equal(240, site.Tempo);
    }

    [Fact]
    public void ライブのMIDIの待ち行列は_固定の数まで貯めて_COMからも読める()
    {
        using var queue = new MfxDataQueue();
        Assert.True(queue.Push(12, 0x00643C90));
        var p = queue.Pointer();
        int count;
        Assert.Equal(HResult.S_OK, ((delegate* unmanaged[Stdcall]<nint, int*, int>)DxCom.Method(p, 4))(p, &count));
        Assert.Equal(1, count);
        MfxData d;
        Assert.Equal(HResult.S_OK, ((delegate* unmanaged[Stdcall]<nint, int, MfxData*, int>)DxCom.Method(p, 5))(p, 0, &d));
        Assert.Equal(12, d.Time);
        Assert.Equal(0x00643C90u, d.Data);
        Assert.Equal(HResult.E_INVALIDARG, ((delegate* unmanaged[Stdcall]<nint, int, MfxData*, int>)DxCom.Method(p, 5))(p, 1, &d));
        for (var i = 1; i < MfxDataQueue.Capacity; i++) Assert.True(queue.Push(0, 0x90));
        Assert.False(queue.Push(0, 0x90));
        queue.Clear();
        Assert.Equal(0, queue.Count);
    }

    [Fact]
    public void 自前のCOMオブジェクトは_持っているインターフェイスだけを返す()
    {
        using var site = new MfxHostSite();
        var p = site.Pointer();
        Assert.Equal(HResult.S_OK, DxCom.QueryInterface(p, DxGuids.IID_IMfxTimeConverter, out var converter));
        Assert.Equal(site.Pointer(1), converter);
        Assert.Equal(HResult.S_OK, DxCom.QueryInterface(converter, DxGuids.IID_IUnknown, out var unknown));
        Assert.Equal(site.Pointer(0), unknown);
        Assert.Equal(HResult.E_NOINTERFACE, DxCom.QueryInterface(p, DxGuids.IID_IPin, out var none));
        Assert.Equal(0, none);
        DxCom.Release(converter);
        DxCom.Release(unknown);
        // GetTicksPerQuarterNote (IMfxTempoMap の 6 番目) は 960
        Assert.Equal(960, ((delegate* unmanaged[Stdcall]<nint, int>)DxCom.Method(p, 5))(p));
    }

    [Fact]
    public void アロケーターは_貸したサンプルが戻るまで使い回さない()
    {
        using var allocator = new DxAllocator(1024);
        Assert.Null(allocator.Lend());
        allocator.CommitCore();
        var a = allocator.Lend()!;
        var b = allocator.Lend()!;
        Assert.NotSame(a, b);
        Assert.True(a.Size >= 1024);
        // 参照が 0 になると、アロケーターへ戻る
        DxCom.AddRef(a.Pointer());
        DxCom.Release(a.Pointer());
        Assert.True(a.InUse);
        DxCom.Release(a.Pointer());
        Assert.False(a.InUse);
        DxCom.Release(b.Pointer());
    }

    [Fact]
    public void メディアタイプは32bit_floatだけを受ける()
    {
        var mt = DxMediaTypes.CreateFloat(48000, 2, DxGuids.MEDIASUBTYPE_PCM);
        try
        {
            Assert.True(DxMediaTypes.IsFloatAudio(&mt, out var channels, out var rate));
            Assert.Equal(2, channels);
            Assert.Equal(48000, rate);
            ((WaveFormatEx*)mt.Format)->FormatTag = WaveFormatEx.WAVE_FORMAT_PCM;
            Assert.False(DxMediaTypes.IsFloatAudio(&mt, out _, out _));
        }
        finally
        {
            DxMediaTypes.Free(ref mt);
        }
    }

    [Fact]
    public void パラメータの0から1への変換と表示()
    {
        var gain = new DxParameterInfo(0, "Gain", "dB", DxParameterType.Float, -12, 12, 0, []);
        Assert.Equal(0.5, gain.Normalize(0), 6);
        Assert.Equal(12f, gain.Denormalize(1));
        Assert.Equal(0, gain.Normalize(-100));
        Assert.Equal("6 dB", gain.Format(6));

        var mode = new DxParameterInfo(1, "Mode", "", DxParameterType.Enum, 0, 2, 0, ["Off", "Soft", "Hard"]);
        Assert.Equal(1f, mode.Denormalize(0.4));
        Assert.Equal("Hard", mode.Format(2));
        var power = new DxParameterInfo(2, "Power", "", DxParameterType.Bool, 0, 1, 1, []);
        Assert.Equal("On", power.Format(1));
    }

    sealed class FakeRegistry(Dictionary<string, List<(string, string?)>> entries, Dictionary<(string, bool), string> servers) : IDxRegistrySource
    {
        public IEnumerable<(string ClassId, string? Description)> Entries(string key) => entries.TryGetValue(key, out var list) ? list : [];

        public string? ServerPath(string classId, bool view64) => servers.TryGetValue((classId, view64), out var p) ? p : null;

        public string? ClassName(string classId) => classId.StartsWith("{3") ? "名前だけのクラス" : null;
    }

    [Fact]
    public void 登録から_DXとDXiと32bitのものを見分ける()
    {
        const string fx = "{11111111-0000-0000-0000-000000000001}";
        const string synth = "{22222222-0000-0000-0000-000000000002}";
        const string both = "{33333333-0000-0000-0000-000000000003}";
        var source = new FakeRegistry(
            new()
            {
                [DxRegistry.EffectKey] = [(fx.ToLowerInvariant(), "Effect"), (both, null), ("こわれた", "x")],
                [DxRegistry.InstrumentKey] = [(synth, "Synth"), (both, "Both")],
            },
            new()
            {
                [(fx, true)] = @"""C:\fx64.dll""",
                [(synth, false)] = @"C:\synth32.dll",
                [(both, true)] = @"C:\both.dll",
            });
        var list = DxRegistry.Enumerate(source);
        Assert.Equal(3, list.Count);
        var e = list.Single(r => r.ClassId == fx);
        Assert.Equal(("Effect", @"C:\fx64.dll", false, true), (e.Name, e.Path, e.IsInstrument, e.Is64BitView));
        var s = list.Single(r => r.ClassId == synth);
        Assert.Equal(("Synth", @"C:\synth32.dll", true, false), (s.Name, s.Path, s.IsInstrument, s.Is64BitView));
        // 両方に登録されていれば、音源を優先する
        Assert.True(list.Single(r => r.ClassId == both).IsInstrument);

        // DLL が見つからない登録は、失敗として返す (形式は、拡張子 .dll でも VST2 ではなく DX)
        var (plugins, failures) = PluginScanService.EnumerateDxPlugins(source);
        Assert.Empty(plugins);
        Assert.Equal(3, failures.Count);
    }

    [Fact]
    public void DXのノードの種類と_読み込めないときのポート()
    {
        PluginNodes.Register();
        var info = new PluginInfo(@"C:\nothing\none.dll", "{44444444-0000-0000-0000-000000000004}", "なし", "", "DXi", PluginKind.Instrument, 64, "DX");
        Assert.Equal(DxNode.TypeId, PluginNodes.TypeIdFor(info));
        Assert.True(PluginNodes.IsPluginType(DxNode.TypeId));
        Assert.NotNull(NodeRegistry.Find(DxNode.TypeId));

        var settings = PluginNodes.CreateSettings(info);
        using var node = new DxNode(settings);
        Assert.False(node.IsLoaded);
        Assert.NotNull(node.Error);
        Assert.True(node.IsInstrument);
        // 音源は、音の入力を出さず、MIDI 入力とステレオの出力
        Assert.Equal(["midi", "out1", "out2"], node.Ports.Select(p => p.Id));
        Assert.Empty(node.GetProgramNames());
        Assert.False(EditorScale.CanSendScale("DX"));

        var captured = new JsonObject();
        node.CaptureState(captured);
        Assert.Equal(0, captured["audioIn"]!.GetValue<int>());
        Assert.True(captured["instrument"]!.GetValue<bool>());
    }
}
