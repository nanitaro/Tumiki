// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using Tumiki.Lv2;
using Tumiki.Lv2.Interop;

namespace Tumiki.Tests;

/// <summary>LV2 の構造体の大きさとずれ。LV2 1.18.10 の C の定義を、x64 の規則で並べた値と比べる。</summary>
public unsafe class Lv2AbiTests
{
    [Fact]
    public void 構造体の大きさがCの定義と同じ()
    {
        Assert.True(Environment.Is64BitProcess);
        Assert.Equal(16, sizeof(Lv2Feature));
        Assert.Equal(64, sizeof(Lv2Descriptor));
        Assert.Equal(32, sizeof(Lv2LibDescriptor));
        Assert.Equal(16, sizeof(Lv2UridMapFeature));
        Assert.Equal(8, sizeof(Lv2Atom));
        Assert.Equal(16, sizeof(Lv2AtomSequence));
        Assert.Equal(16, sizeof(Lv2AtomEvent));
        Assert.Equal(8, sizeof(Lv2AtomObjectBody));
        Assert.Equal(16, sizeof(Lv2AtomPropertyBody));
        Assert.Equal(32, sizeof(Lv2Option));
        Assert.Equal(24, (int)Marshal.OffsetOf<Lv2Option>(nameof(Lv2Option.Value)));
        Assert.Equal(24, sizeof(Lv2WorkerInterface));
        Assert.Equal(16, sizeof(Lv2WorkerSchedule));
        Assert.Equal(16, sizeof(Lv2StateInterface));
        Assert.Equal(24, sizeof(Lv2StateMapPath));
        Assert.Equal(24, sizeof(Lv2LogFeature));
        Assert.Equal(40, sizeof(Lv2UiDescriptor));
        Assert.Equal(24, sizeof(Lv2UiPortSubscribe));
        Assert.Equal(16, sizeof(Lv2ProgramDescriptor));
    }

    [Theory]
    [InlineData("plain %%", true, 0)]
    [InlineData("%d %s %5.2f", true, 3)]
    [InlineData("%d %s %5.2f", false, 4)]
    [InlineData("%lld %*d", false, 4)]
    [InlineData("%n", true, -1)]
    [InlineData("%", true, -1)]
    public void ログの書式が使う引数の数を数える(string format, bool is64Bit, int expected) =>
        Assert.Equal(expected, Lv2Log.CountSlots(Encoding.UTF8.GetBytes(format), is64Bit));
}

/// <summary>C# の関数ポインタで作った偽のプラグインで、ホスト側の受け渡しを確かめる (実物が手元にない機能も含む)。</summary>
public sealed unsafe class Lv2HostTests : IDisposable
{
    const string PropertyUri = "http://example.org/cutoff";
    const string StateKey = "http://example.org/state";

    // ポート: 0 = atom 入力、1 = atom 出力、2 = 制御入力、3 = 遅延、4 = 音の入力、5 = 音の出力
    static readonly void*[] s_ports = new void*[6];
    static readonly List<string> s_events = [];
    static readonly List<string> s_logs = [];
    static Lv2WorkerSchedule* s_schedule;
    static Lv2LogFeature* s_log;
    static float s_property;
    static float s_latency;
    static int s_work, s_response, s_endRun;
    static bool s_echo;
    static byte[] s_restored = [];
    static uint s_restoredType;

    readonly NativeArena _arena = new();
    static NativeArena s_arena = null!;
    readonly Lv2Plugin _plugin;

    public Lv2HostTests()
    {
        s_arena = _arena;
        s_events.Clear();
        s_logs.Clear();
        s_property = 0.5f;
        s_latency = 0;
        s_work = s_response = s_endRun = 0;
        s_echo = false;
        s_restored = [];
        _plugin = Create();
    }

    public void Dispose()
    {
        _plugin.Dispose();
        _arena.Dispose();
    }

    static readonly Lv2ValueInfo s_unit = new(0, 1, 0.5, false, false, false, false, false, [], "");

    static Lv2PortInfo Port(int index, string symbol, Lv2PortType type, bool input, string? designation = null) =>
        new(index, symbol, symbol, type, input, false, s_unit, designation, false, designation == Lv2Uris.Latency, type == Lv2PortType.Atom, type == Lv2PortType.Atom,
            type == Lv2PortType.Atom, type == Lv2PortType.Atom, 0);

    Lv2Plugin Create()
    {
        var info = new Lv2PluginInfo("http://example.org/fake", "Fake", "", @"C:\fake.lv2", "", Lv2Kind.Effect, [], [],
            [Port(0, "events", Lv2PortType.Atom, true), Port(1, "notify", Lv2PortType.Atom, false), Port(2, "gain", Lv2PortType.Control, true),
             Port(3, "latency", Lv2PortType.Control, false, Lv2Uris.Latency), Port(4, "in", Lv2PortType.Audio, true), Port(5, "out", Lv2PortType.Audio, false)],
            [new Lv2PropertyInfo(PropertyUri, "Cutoff", Lv2Uris.AtomFloat, true, s_unit)], null, false);
        var descriptor = _arena.New(new Lv2Descriptor
        {
            Uri = _arena.Text(info.Uri),
            Instantiate = &Instantiate,
            ConnectPort = &Connect,
            Run = &Run,
            Cleanup = &Cleanup,
            ExtensionData = &Extension,
        });
        return new Lv2Plugin(info, null, descriptor, 48000, 256, (_, text) => { lock (s_logs) s_logs.Add(text); });
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    static void* Instantiate(Lv2Descriptor* descriptor, double rate, byte* bundle, Lv2Feature** features)
    {
        for (; *features != null; features++)
        {
            var uri = NativeText.Read((*features)->Uri);
            if (uri == Lv2Uris.WorkerSchedule) s_schedule = (Lv2WorkerSchedule*)(*features)->Data;
            if (uri == Lv2Uris.LogLog) s_log = (Lv2LogFeature*)(*features)->Data;
        }
        return (void*)1;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    static void Connect(void* handle, uint port, void* data) => s_ports[port] = data;

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    static void Cleanup(void* handle) => s_events.Add("cleanup");

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    static void Run(void* handle, uint frames)
    {
        var input = (Lv2AtomSequence*)s_ports[0];
        var output = (Lv2AtomSequence*)s_ports[1];
        var position = (byte*)(input + 1);
        var end = (byte*)input + 8 + input->Atom.Size;
        output->Atom = new Lv2Atom { Size = 8, Type = Urids.Sequence };
        var write = (byte*)(output + 1);
        while (position + 16 <= end)
        {
            var e = (Lv2AtomEvent*)position;
            var body = (byte*)(e + 1);
            var total = 16 + (int)((e->Body.Size + 7) & ~7u);
            if (e->Body.Type == Urids.MidiEvent)
            {
                s_events.Add($"midi@{e->Frames}:{Convert.ToHexString(new ReadOnlySpan<byte>(body, (int)e->Body.Size))}");
                if (s_echo)
                {
                    Unsafe.CopyBlockUnaligned(write, e, (uint)total);
                    write += total;
                    output->Atom.Size += (uint)total;
                }
            }
            else if (e->Body.Type == Urids.Object)
            {
                var otype = ((Lv2AtomObjectBody*)body)->Otype;
                s_events.Add(Lv2Urid.Unmap(otype)!.Split('#')[1]);
                if (otype == Urids.PatchSet) s_property = *(float*)(body + 8 + 24 + 16);
                if (otype == Urids.TimePosition) s_events.Add(Position(body, e->Body.Size));
                if (otype == Urids.PatchGet)
                {
                    // 今の値を patch:Set で知らせる
                    Span<byte> data = new byte[96];
                    var writer = new ObjectWriter(data, Urids.PatchSet);
                    writer.Add(Urids.PatchProperty, Urids.Urid, Lv2Urid.Map(PropertyUri));
                    writer.Add(Urids.PatchValue, Urids.Float, s_property);
                    *(Lv2AtomEvent*)write = new Lv2AtomEvent { Body = new Lv2Atom { Size = (uint)writer.Length, Type = Urids.Object } };
                    data[..writer.Length].CopyTo(new Span<byte>(write + 16, writer.Length));
                    write += 16 + writer.Length;
                    output->Atom.Size += (uint)(16 + writer.Length);
                }
            }
            position += total;
        }
        *(float*)s_ports[3] = s_latency;
        for (uint i = 0; i < frames; i++) ((float*)s_ports[5])[i] = ((float*)s_ports[4])[i] * *(float*)s_ports[2];
        if (s_work == 0 && frames > 0)
        {
            var value = 21;
            s_schedule->ScheduleWork(s_schedule->Handle, 4, &value);
        }
    }

    static string Position(byte* body, uint size)
    {
        var text = new StringBuilder();
        for (var p = body + 8; p < body + size;)
        {
            var property = (Lv2AtomPropertyBody*)p;
            var value = p + 16;
            var number = property->Value.Type == Urids.Float ? *(float*)value : property->Value.Type == Urids.Double ? *(double*)value
                : property->Value.Type == Urids.Long ? *(long*)value : *(int*)value;
            text.Append(Lv2Urid.Unmap(property->Key)!.Split('#')[1]).Append('=').Append(number).Append(' ');
            p = value + ((property->Value.Size + 7) & ~7u);
        }
        return text.ToString().Trim();
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    static int Work(void* handle, delegate* unmanaged[Cdecl]<void*, uint, void*, int> respond, void* respondHandle, uint size, void* data)
    {
        var value = *(int*)data * 2;
        s_work = value;
        return respond(respondHandle, 4, &value);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    static int WorkResponse(void* handle, uint size, void* data)
    {
        s_response = *(int*)data;
        return 0;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    static int EndRun(void* handle)
    {
        s_endRun++;
        return 0;
    }

    /// <summary>URID を含む Tuple を預ける。</summary>
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    static int Save(void* handle, delegate* unmanaged[Cdecl]<void*, uint, void*, nuint, uint, uint, int> store, void* storeHandle, uint flags, Lv2Feature** features)
    {
        var data = stackalloc uint[4] { 4, Urids.Urid, Lv2Urid.Map(PropertyUri), 0 };
        // ポインターを含むと言う値は、断られる
        if (store(storeHandle, 999, data, 4, Urids.Int, 0) != Lv2StateStatus.ErrorBadFlags) return 1;
        return store(storeHandle, Lv2Urid.Map(StateKey), data, 16, Urids.Tuple, (uint)Lv2StateFlags.IsPod);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    static int Restore(void* handle, delegate* unmanaged[Cdecl]<void*, uint, nuint*, uint*, uint*, void*> retrieve, void* retrieveHandle, uint flags, Lv2Feature** features)
    {
        nuint size;
        uint type, valueFlags;
        var data = retrieve(retrieveHandle, Lv2Urid.Map(StateKey), &size, &type, &valueFlags);
        if (data == null) return 1;
        s_restored = new ReadOnlySpan<byte>(data, (int)size).ToArray();
        s_restoredType = type;
        return retrieve(retrieveHandle, 123456, &size, &type, &valueFlags) == null ? 0 : 1;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    static void* Extension(byte* uri) => NativeText.Read(uri) switch
    {
        Lv2Uris.WorkerInterface => s_arena.New(new Lv2WorkerInterface { Work = &Work, WorkResponse = &WorkResponse, EndRun = &EndRun }),
        Lv2Uris.StateInterface => s_arena.New(new Lv2StateInterface { Save = &Save, Restore = &Restore }),
        _ => null,
    };

    [Fact]
    public void MIDIは時刻の順に並び_SysExも行き来する()
    {
        s_echo = true;
        byte[] sysEx = [0xF0, 0x7E, 0x7F, 0x09, 0x01, 0xF7];
        _plugin.EnqueueMidi(0, 100, 0x80, 60, 0);
        _plugin.EnqueueMidi(0, 10, sysEx);
        _plugin.EnqueueMidi(0, 10, 0xC0, 5, 0);
        Assert.True(_plugin.Process(256));
        // プログラムチェンジは 2 バイト。同じ時刻は、足した順
        Assert.Equal(["midi@10:F07E7F0901F7", "midi@10:C005", "midi@100:803C00"], s_events.Where(e => e.StartsWith("midi")));
        Assert.Equal(3, _plugin.MidiOutCount);
        Assert.Equal(sysEx, _plugin.GetMidiOut(0, out var offset).ToArray());
        Assert.Equal(10, offset);

        // 前のブロックの分を、もう一度渡さない
        s_events.Clear();
        _plugin.Process(256);
        Assert.DoesNotContain(s_events, e => e.StartsWith("midi"));
    }

    [Fact]
    public void patchのパラメータを送り_プラグインの値を読み取る()
    {
        var parameter = Assert.Single(_plugin.Parameters, p => p.Key == PropertyUri);
        s_property = 0.75f;
        _plugin.Process(64);
        Assert.Contains("Get", s_events);
        Assert.Equal(0.75, _plugin.GetValue(parameter), 5);

        _plugin.SetValue(parameter, 0.25);
        Assert.True(_plugin.HasPendingMessages);
        _plugin.RunIdle();
        Assert.Equal(0.25f, s_property);
        Assert.False(_plugin.HasPendingMessages);

        _plugin.SetValue(parameter, double.NaN);
        Assert.Equal(0.25, _plugin.GetValue(parameter));
    }

    [Fact]
    public void 時間情報は_再生中は毎回_停止中は変わったときだけ渡す()
    {
        int Positions() => s_events.Count(e => e == "Position");
        _plugin.SetTransport(120, false, 6, 8, 0, 0);
        _plugin.Process(64);
        _plugin.Process(64);
        Assert.Equal(1, Positions());
        _plugin.SetTransport(120, true, 6, 8, 48000, 3.5);
        _plugin.Process(64);
        _plugin.Process(64);
        Assert.Equal(3, Positions());
        // 6/8 の 4 分音符 3.5 個 = 8 分音符 7 個 = 2 小節目の 2 拍目
        Assert.Equal("frame=48000 speed=1 bar=1 barBeat=1 beat=7 beatUnit=8 beatsPerBar=6 beatsPerMinute=120", s_events[^1]);
    }

    [Fact]
    public void 裏の仕事は_別のスレッドで行い_結果を次の処理のあとに渡す()
    {
        _plugin.Process(64);
        Assert.True(SpinWait.SpinUntil(() => Volatile.Read(ref s_work) == 42, 5000));
        // 仕事が終わってから応答を書くので、届くまで処理を続ける
        Assert.True(SpinWait.SpinUntil(() => { _plugin.Process(64); return s_response == 42; }, 5000));
        Assert.True(s_endRun >= 2);
    }

    [Fact]
    public void 遅延の変化を_処理のスレッドの外で知らせる()
    {
        using var changed = new ManualResetEventSlim();
        var thread = 0;
        _plugin.LatencyChanged += (_, _) => { thread = Environment.CurrentManagedThreadId; changed.Set(); };
        s_latency = 480;
        _plugin.Process(64);
        Assert.Equal(480, _plugin.LatencySamples);
        Assert.True(changed.Wait(5000, TestContext.Current.CancellationToken));
        Assert.NotEqual(0, thread);
    }

    [Fact]
    public void 状態の中のURIDを_URIで保存して_今の番号に直す()
    {
        var gain = Assert.Single(_plugin.Parameters, p => p.Key == "gain");
        _plugin.SetValue(gain, 0.125);
        var bytes = _plugin.SaveState();
        Assert.Contains(PropertyUri, Encoding.UTF8.GetString(bytes));

        _plugin.SetValue(gain, 1);
        _plugin.LoadState(bytes);
        Assert.Equal(0.125, _plugin.GetValue(gain));
        Assert.Equal(Urids.Tuple, s_restoredType);
        Assert.Equal(Lv2Urid.Map(PropertyUri), BitConverter.ToUInt32(s_restored, 8));

        // 別の起動で番号が違っていた場合: 値の中の番号を変えておいても、URI から今の番号に直る
        var at = bytes.AsSpan().IndexOf(s_restored);
        Assert.True(at > 0);
        BitConverter.TryWriteBytes(bytes.AsSpan(at + 4), 77777u);
        BitConverter.TryWriteBytes(bytes.AsSpan(at + 8), 88888u);
        _plugin.LoadState(bytes);
        Assert.Equal(Urids.Urid, BitConverter.ToUInt32(s_restored, 4));
        Assert.Equal(Lv2Urid.Map(PropertyUri), BitConverter.ToUInt32(s_restored, 8));
    }

    [Fact]
    public void 壊れた状態は_例外にする()
    {
        var bytes = _plugin.SaveState();
        Assert.Throws<InvalidDataException>(() => _plugin.LoadState([]));
        Assert.Throws<InvalidDataException>(() => _plugin.LoadState([1, 2, 3, 4, 5, 6, 7, 8, 9]));
        for (int length = 1; length < bytes.Length; length++)
            Assert.Throws<InvalidDataException>(() => _plugin.LoadState(bytes[..length]));
    }

    [Fact]
    public void ログを整形して受け取る()
    {
        var printf = (delegate* unmanaged[Cdecl]<void*, uint, byte*, nint, byte*, long, int>)s_log->Printf;
        printf(s_log->Handle, Urids.LogError, _arena.Text("n=%d s=%s f=%.2f"), 12, _arena.Text("abc"), BitConverter.DoubleToInt64Bits(1.5));
        Assert.Equal("n=12 s=abc f=1.50", Assert.Single(s_logs));
    }

    [Fact]
    public void リングは_端をまたいでも中身を保ち_あふれたら断る()
    {
        using var ring = new MessageRing(1024);
        var source = stackalloc byte[300];
        var target = stackalloc byte[ring.MaxMessage];
        for (int round = 0; round < 50; round++)
        {
            for (int i = 0; i < 300; i++) source[i] = (byte)(i + round);
            Assert.True(ring.TryWrite((uint)round, source, 300));
            Assert.True(ring.TryRead(target, out var tag, out var size));
            Assert.Equal(((uint)round, 300u), (tag, size));
            Assert.True(new ReadOnlySpan<byte>(source, 300).SequenceEqual(new ReadOnlySpan<byte>(target, 300)));
        }
        var written = 0;
        while (ring.TryWrite(0, source, 300)) written++;
        Assert.Equal(3, written);
        Assert.False(ring.TryWrite(0, source, 100_000));
    }
}
