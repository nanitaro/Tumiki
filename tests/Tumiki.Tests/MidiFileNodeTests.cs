// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Text.Json.Nodes;
using NAudio.Midi;
using Tumiki.Audio.Engine;
using Tumiki.Audio.Nodes;
using MidiMessage = Tumiki.Audio.Engine.MidiMessage;

namespace Tumiki.Tests;

/// <summary>MIDI ファイルの再生・録音ノード。</summary>
public sealed class MidiFileNodeTests : IDisposable
{
    const int Rate = 48000;
    const int Beat = 24000; // 120 BPM、48 kHz での 1 拍

    readonly string _folder;

    public MidiFileNodeTests()
    {
        _folder = Path.Combine(AppContext.BaseDirectory, "MidiFileNodeTests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_folder);
    }

    public void Dispose()
    {
        if (Directory.Exists(_folder) && Path.GetFullPath(_folder).StartsWith(AppContext.BaseDirectory, StringComparison.OrdinalIgnoreCase))
            Directory.Delete(_folder, recursive: true);
    }

    /// <summary>(拍の位置, 状態, データ 1, データ 2) の並びから、標準 MIDI ファイルを作る。</summary>
    string MakeFile(string name, params (double Beat, int Status, int D1, int D2)[] events)
    {
        var collection = new MidiEventCollection(1, 480);
        var track = collection.AddTrack();
        foreach (var e in events)
        {
            var midi = MidiEvent.FromRawMessage(e.Status | (e.D1 << 8) | (e.D2 << 16));
            midi.AbsoluteTime = (long)Math.Round(e.Beat * 480);
            track.Add(midi);
        }
        collection.PrepareForExport();
        var path = Path.Combine(_folder, name);
        MidiFile.Export(path, collection);
        return path;
    }

    /// <summary>テストの取り消しで、読み込みも止まるようにして読む。</summary>
    static MidiSequence Load(string path) => MidiSequence.Load(path, TestContext.Current.CancellationToken);

    static MidiFilePlayerNode LoadedPlayer(string path, bool loop = false, bool follow = true, bool applyTempo = false)
    {
        var node = new MidiFilePlayerNode(new JsonObject { ["path"] = path, ["loop"] = loop, ["followTransport"] = follow, ["applyTempo"] = applyTempo });
        node.Prepare(new EngineFormat(Rate, 1024));
        // 別のスレッドで読み込むので、読み終わるまで待つ
        SpinWait.SpinUntil(() => node.Status.Contains("イベント") || node.Status.Contains("読み込めません"), 5000);
        return node;
    }

    /// <summary>トランスポートを進めながらノードを動かし、出た MIDI を (位置, 状態, データ 1, データ 2) で集める。</summary>
    static List<(long Position, byte Status, byte D1, byte D2)> Play(MidiFilePlayerNode node, int block, int total, Action<Transport, long>? before = null)
    {
        var transport = new Transport { Tempo = 120, IsPlaying = true };
        var ctx = new ProcessContext(0, 0, 0, 1, block) { Frames = block, SampleRate = Rate };
        var result = new List<(long, byte, byte, byte)>();
        for (long position = 0; position < total; position += block)
        {
            before?.Invoke(transport, position);
            ctx.Transport = transport.Begin();
            ctx.MidiOutputs[0].Clear();
            node.Process(ctx);
            foreach (var m in ctx.MidiOutputs[0].Messages) result.Add((position + m.Offset, m.Status, m.Data1, m.Data2));
            transport.Advance(block, Rate);
        }
        return result;
    }

    [Theory]
    [InlineData(256)] // 拍がブロックの途中に来る
    [InlineData(480)] // 拍がブロックの境目ちょうどに来る
    public void 拍の位置のとおりに_サンプル単位で出る(int block)
    {
        var path = MakeFile("a.mid", (0, 0x90, 60, 100), (1, 0x80, 60, 0), (1, 0x90, 62, 90), (2, 0x80, 62, 0));
        using var node = LoadedPlayer(path);

        var midi = Play(node, block, Beat * 3);

        Assert.Equal(
            [(0L, (byte)0x90, (byte)60, (byte)100), (Beat, (byte)0x80, (byte)60, (byte)0), (Beat, (byte)0x90, (byte)62, (byte)90), (2L * Beat, (byte)0x80, (byte)62, (byte)0)],
            midi);
    }

    [Fact]
    public void 繰り返すと_曲の長さごとに戻り_ループの終わりで鳴っていたノートを止める()
    {
        // 2 拍の曲。ノートは 1.5 拍まで鳴り続け、曲の終わり (2 拍) の前に止まる。
        // もう 1 つは止めないまま終わる (ループの終わりで止められるはず)
        var path = MakeFile("loop.mid", (0, 0x90, 60, 100), (1, 0x90, 64, 100), (1.5, 0x80, 60, 0), (1.9, 0xB0, 7, 100));
        using var node = LoadedPlayer(path, loop: true);

        var midi = Play(node, 480, Beat * 4 + 480);

        var noteOns = midi.Where(m => m.Status == 0x90 && m.D1 == 60).Select(m => m.Position).ToList();
        Assert.Equal([0L, 2L * Beat, 4L * Beat], noteOns);
        // 64 は止められないまま曲の終わりになるので、ループの終わり (2 拍) までに、ノートオフが出る
        var offs64 = midi.Where(m => m.Status == 0x80 && m.D1 == 64).Select(m => m.Position).ToList();
        Assert.Equal(2, offs64.Count);
        Assert.InRange(offs64[0], 2L * Beat - 1, 2L * Beat + 480); // 境目ちょうどのときは、ブロックの最後の 1 サンプルに置く
    }

    [Fact]
    public void 止めたり位置を移したときは_鳴らしたままのノートを止める()
    {
        var path = MakeFile("hold.mid", (0, 0x90, 60, 100), (4, 0x80, 60, 0));
        using var node = LoadedPlayer(path);

        var midi = Play(node, 480, Beat, (transport, position) =>
        {
            if (position == 9600) transport.IsPlaying = false; // 途中で止める
        });

        Assert.Contains(midi, m => m.Status == 0x90 && m.D1 == 60);
        Assert.Contains(midi, m => m.Status == 0x80 && m.D1 == 60 && m.Position >= 9600);
    }

    [Fact]
    public void トランスポートに合わせない設定では_止まっていても先頭から進む()
    {
        var path = MakeFile("free.mid", (0, 0x90, 60, 100), (1, 0x90, 62, 100));
        using var node = LoadedPlayer(path, follow: false);

        var midi = Play(node, 480, Beat * 2, (transport, _) => transport.IsPlaying = false);

        Assert.Equal([0L, (long)Beat], midi.Where(m => m.Status == 0x90).Select(m => m.Position));
    }

    [Fact]
    public void SysExも_ファイルから出る()
    {
        var collection = new MidiEventCollection(1, 480);
        var track = collection.AddTrack();
        track.Add(new SysexEvent(0, [0x7E, 0x7F, 0x09, 0x01]));
        collection.PrepareForExport();
        var path = Path.Combine(_folder, "sysex.mid");
        MidiFile.Export(path, collection);
        using var node = LoadedPlayer(path);

        var ctx = new ProcessContext(0, 0, 0, 1, 480) { Frames = 480, SampleRate = Rate };
        ctx.Transport = new Transport { Tempo = 120, IsPlaying = true }.Begin();
        node.Process(ctx);

        var m = Assert.Single(ctx.MidiOutputs[0].Messages.ToArray());
        Assert.True(m.IsSysEx);
        Assert.Equal([0xF0, 0x7E, 0x7F, 0x09, 0x01, 0xF7], ctx.MidiOutputs[0].GetSysEx(m).ToArray());
    }

    /// <summary>トラック 1 本の標準 MIDI ファイル (形式 0、480 分解能) を、トラックのバイト列からそのまま作る (NAudio の書き手を通さない)。</summary>
    string MakeRawFile(string name, params byte[] track)
    {
        byte[] header = [0x4D, 0x54, 0x68, 0x64, 0, 0, 0, 6, 0, 0, 0, 1, 0x01, 0xE0, 0x4D, 0x54, 0x72, 0x6B,
            (byte)(track.Length >> 24), (byte)(track.Length >> 16), (byte)(track.Length >> 8), (byte)track.Length];
        var path = Path.Combine(_folder, name);
        File.WriteAllBytes(path, [.. header, .. track]);
        return path;
    }

    [Fact]
    public void ほかのソフトが作った長さ付きのSysExを_長さを混ぜずに出す()
    {
        // SMF の書式: F0 <長さ> 中身 F7。以前は NAudio が長さを中身として読み、F0 05 7E … を送っていた
        var path = MakeRawFile("gm-reset.mid", 0x00, 0xF0, 0x05, 0x7E, 0x7F, 0x09, 0x01, 0xF7, 0x00, 0xFF, 0x2F, 0x00);
        using var node = LoadedPlayer(path);

        var ctx = new ProcessContext(0, 0, 0, 1, 480) { Frames = 480, SampleRate = Rate };
        ctx.Transport = new Transport { Tempo = 120, IsPlaying = true }.Begin();
        node.Process(ctx);

        var m = Assert.Single(ctx.MidiOutputs[0].Messages.ToArray());
        Assert.Equal([0xF0, 0x7E, 0x7F, 0x09, 0x01, 0xF7], ctx.MidiOutputs[0].GetSysEx(m).ToArray());
    }

    [Fact]
    public void SysExの長さがファイルの残りより長くても_落ちず_そのSysExは出さない()
    {
        // 読み込みは寛容 (strictChecking なし) なので、壊れたイベントは NAudio が飛ばす
        var path = MakeRawFile("bad-sysex.mid", 0x00, 0xF0, 0x7F, 0x7E, 0x7F, 0x09, 0x01, 0xF7, 0x00, 0xFF, 0x2F, 0x00);

        var sequence = Load(path);

        Assert.Empty(sequence.SysExTable);
    }

    [Fact]
    public void 読めないファイルは_状態に理由を出し_無音のままになる()
    {
        var path = Path.Combine(_folder, "broken.mid");
        File.WriteAllText(path, "MIDI ではない");
        using var node = LoadedPlayer(path);

        Assert.StartsWith("読み込めません", node.Status);
        Assert.Empty(Play(node, 480, Beat));
    }

    // ---- テンポを画面に反映する ----

    /// <summary>テンポの変化 (拍の位置, BPM) と、最後のノートの位置を持つファイルを作る。</summary>
    string MakeTempoFile(string name, double lastNoteBeat, params (double Beat, double Bpm)[] tempos)
    {
        var collection = new MidiEventCollection(1, 480);
        var track = collection.AddTrack();
        foreach (var (beat, bpm) in tempos)
            track.Add(new TempoEvent((int)Math.Round(60_000_000.0 / bpm), (long)Math.Round(beat * 480)));
        track.Add(MidiEvent.FromRawMessage(0x90 | (60 << 8) | (100 << 16)));
        var last = MidiEvent.FromRawMessage(0x80 | (60 << 8));
        last.AbsoluteTime = (long)Math.Round(lastNoteBeat * 480);
        track.Add(last);
        collection.PrepareForExport();
        var path = Path.Combine(_folder, name);
        MidiFile.Export(path, collection);
        return path;
    }

    static MidiFilePlayerNode TempoPlayer(string path, bool apply = true, bool loop = false) =>
        LoadedPlayer(path, loop, follow: true, apply);

    [Fact]
    public void ファイルのテンポの表は_位置ごとに引け_テンポがなければnull()
    {
        var withTempo = Load(MakeTempoFile("t.mid", 3, (0, 100), (2, 150)));
        Assert.Equal(100, withTempo.TempoAt(0));
        Assert.Equal(100, withTempo.TempoAt(1.99));
        Assert.Equal(150, withTempo.TempoAt(2));
        Assert.Equal(150, withTempo.TempoAt(99));
        Assert.Equal(100, withTempo.TempoAt(-1)); // 最初のテンポより前は、最初のテンポ

        var without = Load(MakeFile("none.mid", (0, 0x90, 60, 100), (1, 0x80, 60, 0)));
        Assert.Null(without.TempoAt(0));
    }

    [Fact]
    public void テンポを反映する設定のときだけ_位置のテンポを返し_繰り返しでは折り返す()
    {
        var path = MakeTempoFile("loop-tempo.mid", 3.9, (0, 100), (2, 150));
        using var apply = TempoPlayer(path, loop: true);
        using var plain = TempoPlayer(path, apply: false);

        var transport = new Transport { Tempo = 120, IsPlaying = true };
        double? At(MidiFilePlayerNode node, double ppq)
        {
            transport.Locate(ppq);
            transport.Begin();
            return node.TempoFor(transport);
        }

        Assert.Equal(100, At(apply, 0));
        Assert.Equal(150, At(apply, 2.5));
        Assert.Equal(100, At(apply, 5)); // 4 拍でループ: 1 拍目に戻る
        Assert.Equal(150, At(apply, 6.5));
        Assert.Null(At(plain, 2.5)); // 反映しない設定
        Assert.True(apply.HasTempoMap);
    }

    [Fact]
    public void タップは_ブロックごとに画面のテンポをファイルのテンポにする()
    {
        var path = MakeTempoFile("tap.mid", 3.9, (0, 100), (2, 150));
        using var node = TempoPlayer(path);
        var tap = new Tumiki.Audio.Session.MidiFileTempoTap(() => node, () => false);
        var transport = new Transport { Tempo = 120, IsPlaying = true };
        var ctx = new ProcessContext(0, 0, 0, 1, 480) { Frames = 480, SampleRate = Rate };

        var tempos = new List<(double Position, double Tempo)>();
        for (int i = 0; i < 400 && transport.PositionPpq < 3; i++)
        {
            tap.BeforeTransport(480, transport);
            ctx.Transport = transport.Begin();
            ctx.MidiOutputs[0].Clear();
            node.Process(ctx);
            tempos.Add((ctx.Transport.PositionPpq, ctx.Transport.Tempo));
            transport.Advance(480, Rate);
        }

        Assert.Equal(100, tempos[0].Tempo); // 最初のブロックから、ファイルのテンポ
        Assert.All(tempos.Where(t => t.Position < 1.9), t => Assert.Equal(100, t.Tempo));
        Assert.All(tempos.Where(t => t.Position >= 2.1), t => Assert.Equal(150, t.Tempo));
    }

    [Fact]
    public void 外部のクロックが届いているあいだは_タップは何も書かず_止まるとファイルのテンポに戻る()
    {
        var path = MakeTempoFile("ext.mid", 3.9, (0, 100));
        using var node = TempoPlayer(path);
        var external = true;
        var tap = new Tumiki.Audio.Session.MidiFileTempoTap(() => node, () => external);
        var transport = new Transport { Tempo = 133, IsPlaying = true };

        tap.BeforeTransport(480, transport);
        Assert.Equal(133, transport.Tempo); // 外部優先: 触らない

        external = false;
        tap.BeforeTransport(480, transport);
        Assert.Equal(100, transport.Tempo);
    }

    [Fact]
    public void 反映する相手がいないか_ファイルにテンポがなければ_タップは画面のテンポを触らない()
    {
        var transport = new Transport { Tempo = 133, IsPlaying = true };
        new Tumiki.Audio.Session.MidiFileTempoTap(() => null, () => false).BeforeTransport(480, transport);
        Assert.Equal(133, transport.Tempo);

        using var noTempo = TempoPlayer(MakeFile("nt.mid", (0, 0x90, 60, 100), (1, 0x80, 60, 0)));
        new Tumiki.Audio.Session.MidiFileTempoTap(() => noTempo, () => false).BeforeTransport(480, transport);
        Assert.Equal(133, transport.Tempo);
    }

    [Fact]
    public void テンポを反映するノードは1つだけ_あとから選んだほうが優先で_取り消し1回で戻る()
    {
        using var session = new Tumiki.Audio.Session.GraphSession();
        var first = session.AddNode(MidiFilePlayerNode.TypeId, 0, 0);
        var second = session.AddNode(MidiFilePlayerNode.TypeId, 100, 0);
        bool Applies(Tumiki.Core.Graph.NodeModel n) => n.Settings["applyTempo"]?.GetValue<bool>() ?? false;

        Assert.Empty(session.SetMidiTempoSource(first.Id));
        Assert.True(Applies(first));

        var changed = session.SetMidiTempoSource(second.Id);

        Assert.Equal([first.Id], changed);
        Assert.False(Applies(first));
        Assert.True(Applies(second));

        session.History.Undo(session);
        Assert.True(Applies(first));
        Assert.False(Applies(second));
    }

    [Fact]
    public void 貼り付けや読み込みでも_テンポを反映するノードは1つに絞られる()
    {
        using var session = new Tumiki.Audio.Session.GraphSession();
        var existing = session.AddNode(MidiFilePlayerNode.TypeId, 0, 0);
        session.SetMidiTempoSource(existing.Id);

        // 貼り付け: すでにあれば、貼ったほうを外す
        var pasted = new Tumiki.Core.Project.NodeDocument { Id = Guid.NewGuid(), TypeId = MidiFilePlayerNode.TypeId, Name = "再生", Settings = new JsonObject { ["applyTempo"] = true } };
        session.LimitTempoSources([pasted], includeExisting: true);
        Assert.False(pasted.Settings["applyTempo"]!.GetValue<bool>());

        // 読み込み: 複数あれば、最初の 1 つだけ残す
        JsonObject On() => new() { ["applyTempo"] = true };
        var a = new Tumiki.Core.Project.NodeDocument { Id = Guid.NewGuid(), TypeId = MidiFilePlayerNode.TypeId, Name = "A", Settings = On() };
        var b = new Tumiki.Core.Project.NodeDocument { Id = Guid.NewGuid(), TypeId = MidiFilePlayerNode.TypeId, Name = "B", Settings = On() };
        session.LimitTempoSources([a, b], includeExisting: false);
        Assert.True(a.Settings["applyTempo"]!.GetValue<bool>());
        Assert.False(b.Settings["applyTempo"]!.GetValue<bool>());
    }

    [Fact]
    public void 新規作成のあと_前のグラフの再生ノードをテンポの元として握らない()
    {
        using var session = new Tumiki.Audio.Session.GraphSession();
        var weak = AddTempoSource(session);
        session.New();
        Assert.False(session.IsTempoFromFile);
        GC.Collect();
        GC.WaitForPendingFinalizers();
        Assert.False(weak.IsAlive);
    }

    // テストのメソッドのローカル変数がノードを握らないよう、別のメソッドで作って弱い参照だけを返す
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    static WeakReference AddTempoSource(Tumiki.Audio.Session.GraphSession session)
    {
        var model = session.AddNode(MidiFilePlayerNode.TypeId, 0, 0, new JsonObject { ["applyTempo"] = true });
        return new WeakReference(session.GetNode(model.Id));
    }

    // ---- 録音 ----

    /// <summary>録音ノードに、トランスポートの位置に合わせて MIDI を流す。(ブロック内の位置, メッセージ) の並びを、先頭からの位置で渡す。</summary>
    static void Feed(MidiFileRecorderNode node, int block, int total, params (long Position, byte Status, byte D1, byte D2)[] events)
    {
        var transport = new Transport { Tempo = 120, IsPlaying = true };
        var ctx = new ProcessContext(0, 0, 1, 0, block) { Frames = block, SampleRate = Rate };
        for (long position = 0; position < total; position += block)
        {
            ctx.Transport = transport.Begin();
            ctx.MidiInputs[0].Clear();
            foreach (var e in events.Where(e => e.Position >= position && e.Position < position + block))
                ctx.MidiInputs[0].Add(new MidiMessage((int)(e.Position - position), e.Status, e.D1, e.D2));
            node.Process(ctx);
            transport.Advance(block, Rate);
        }
    }

    [Fact]
    public void 録音を切ると_ファイルへ書かれ_再生ノードで同じ位置に読み戻せる()
    {
        var path = Path.Combine(_folder, "rec.mid");
        using var recorder = new MidiFileRecorderNode(new JsonObject { ["path"] = path, ["armed"] = true });
        recorder.Prepare(new EngineFormat(Rate, 480));

        Feed(recorder, 480, Beat * 3, (0, 0x90, 60, 100), (Beat, 0x80, 60, 0), (Beat + 1000, 0xB0, 7, 64), (2 * Beat, 0xE0, 0, 64));
        Assert.False(File.Exists(path)); // 録音中は書かない
        recorder.TryApplySettings(new JsonObject { ["path"] = path, ["armed"] = false });

        Assert.True(File.Exists(path), recorder.Status);
        var sequence = Load(path);
        Assert.Equal(4, sequence.Count);
        Assert.Equal([0.0, 1.0, Math.Round(1.0 + 1000 / (double)Beat, 2), 2.0], sequence.Ppq.Select(p => Math.Round(p, 2)).ToArray());
        Assert.Equal(0x90 | (60 << 8) | (100 << 16), sequence.Raw[0]);
        // 録ったときのテンポが、ファイルに入っている
        var tempo = new MidiFile(path, false).Events[0].OfType<TempoEvent>().Single();
        Assert.Equal(120, tempo.Tempo, 1);
    }

    [Fact]
    public void 保存先の拡張子がMIDIでなければ_midで書く()
    {
        var path = Path.Combine(_folder, "rec.bat");
        using var recorder = new MidiFileRecorderNode(new JsonObject { ["path"] = path, ["armed"] = true });
        recorder.Prepare(new EngineFormat(Rate, 480));

        Feed(recorder, 480, Beat, (0, 0x90, 60, 100));
        recorder.TryApplySettings(new JsonObject { ["path"] = path, ["armed"] = false });

        Assert.False(File.Exists(path));
        Assert.Equal(["rec.mid"], Directory.GetFiles(_folder).Select(Path.GetFileName));
        Assert.Equal(1, Load(Path.Combine(_folder, "rec.mid")).Count);
    }

    [Fact]
    public void 読まない印の付いた保存先には_録音しない()
    {
        var path = Path.Combine(_folder, "rec.mid");
        var settings = new JsonObject { ["path"] = path, ["armed"] = true, [Tumiki.Audio.Session.ProjectOpenCheck.PathBlockedKey] = true };
        using var recorder = new MidiFileRecorderNode(settings);
        recorder.Prepare(new EngineFormat(Rate, 480));

        Feed(recorder, 480, Beat, (0, 0x90, 60, 100));
        recorder.TryApplySettings(new JsonObject { ["path"] = path, ["armed"] = false, [Tumiki.Audio.Session.ProjectOpenCheck.PathBlockedKey] = true });

        Assert.Empty(Directory.GetFiles(_folder));
        Assert.Contains("ネットワーク上のファイル", recorder.Status);
    }

    /// <summary>録音ノードを 1 ブロック動かす。adds でブロックの入力を作る。</summary>
    static void FeedBlock(MidiFileRecorderNode node, Transport transport, Action<MidiBuffer> adds, int block = 480)
    {
        var ctx = new ProcessContext(0, 0, 1, 0, block) { Frames = block, SampleRate = Rate };
        ctx.Transport = transport.Begin();
        adds(ctx.MidiInputs[0]);
        node.Process(ctx);
        transport.Advance(block, Rate);
    }

    static readonly byte[] GmReset = [0xF0, 0x7E, 0x7F, 0x09, 0x01, 0xF7];

    [Fact]
    public void SysExも録り_標準MIDIファイルの書式で長さ付きで書く()
    {
        var path = Path.Combine(_folder, "rec-sysex.mid");
        using var recorder = new MidiFileRecorderNode(new JsonObject { ["path"] = path, ["armed"] = true });
        recorder.Prepare(new EngineFormat(Rate, 480));
        var transport = new Transport { Tempo = 120, IsPlaying = true };
        // 同じ位置に、SysEx → ノートオン。クロックなどのシステムメッセージは録らない
        FeedBlock(recorder, transport, midi =>
        {
            midi.Add(new MidiMessage(0, 0xF8, 0, 0));
            midi.AddSysEx(10, GmReset);
            midi.Add(new MidiMessage(10, 0x90, 60, 100));
            midi.Add(new MidiMessage(20, 0xFE, 0, 0));
        });
        recorder.TryApplySettings(new JsonObject { ["path"] = path, ["armed"] = false });

        // バイト列で、F0 05 7E 7F 09 01 F7 (長さ 5 = 中身 4 + F7) が入っていることを見る
        var bytes = File.ReadAllBytes(path);
        byte[] expected = [0xF0, 0x05, 0x7E, 0x7F, 0x09, 0x01, 0xF7];
        Assert.True(bytes.AsSpan().IndexOf(expected) >= 0, BitConverter.ToString(bytes));
        Assert.DoesNotContain((byte)0xF8, bytes);
        Assert.DoesNotContain((byte)0xFE, bytes);

        var sequence = Load(path);
        Assert.Equal(2, sequence.Count);
        Assert.Equal(GmReset, sequence.SysExTable[sequence.SysEx[0]]);
        Assert.Equal(-1, sequence.SysEx[1]);
        Assert.Equal(0x90 | (60 << 8) | (100 << 16), sequence.Raw[1]);
    }

    [Fact]
    public void 長いSysExも_2バイトの長さで書いて読み戻せる()
    {
        var path = Path.Combine(_folder, "rec-long-sysex.mid");
        using var recorder = new MidiFileRecorderNode(new JsonObject { ["path"] = path, ["armed"] = true });
        recorder.Prepare(new EngineFormat(Rate, 480));
        byte[] body = [0xF0, .. Enumerable.Range(0, 300).Select(i => (byte)(i & 0x7F)), 0xF7];
        FeedBlock(recorder, new Transport { Tempo = 120, IsPlaying = true }, midi => midi.AddSysEx(0, body));
        recorder.TryApplySettings(new JsonObject { ["path"] = path, ["armed"] = false });

        var bytes = File.ReadAllBytes(path);
        // 長さ 301 = 0x82 0x2D
        Assert.True(bytes.AsSpan().IndexOf([(byte)0xF0, (byte)0x82, (byte)0x2D, (byte)0x00]) >= 0);
        var sequence = Load(path);
        Assert.Equal(body, sequence.SysExTable.Single());
    }

    [Fact]
    public void SysExの領域があふれたら_捨てて数え_録れた分は書く()
    {
        var path = Path.Combine(_folder, "rec-sysex-full.mid");
        using var recorder = new MidiFileRecorderNode(new JsonObject { ["path"] = path, ["armed"] = true });
        recorder.Prepare(new EngineFormat(Rate, 480));
        var transport = new Transport { Tempo = 120, IsPlaying = true };
        byte[] body = [0xF0, .. new byte[4094], 0xF7]; // 4 KB
        var total = MidiFileRecorderNode.SysExCapacityBytes / body.Length + 3;
        for (int i = 0; i < total; i++)
            FeedBlock(recorder, transport, midi => { midi.AddSysEx(0, body); midi.Add(new MidiMessage(1, 0x90, 60, 100)); });
        recorder.TryApplySettings(new JsonObject { ["path"] = path, ["armed"] = false });

        Assert.Contains("3 個は収まらず捨てました", recorder.Status);
        var sequence = Load(path);
        Assert.Equal(MidiFileRecorderNode.SysExCapacityBytes / body.Length, sequence.SysExTable.Length);
        Assert.Equal(total, sequence.Raw.Count(r => r == (0x90 | (60 << 8) | (100 << 16)))); // ノートは捨てない
    }

    [Theory]
    [InlineData(96)]
    [InlineData(120)]
    [InlineData(480)]
    [InlineData(960)]
    [InlineData(1920)]
    public void 指定した分解能で書かれ_読み戻した位置の誤差は半tick以内(int resolution)
    {
        var path = Path.Combine(_folder, $"res{resolution}.mid");
        double[] ppq = [0.0, 0.3333, 1.0, 2.7071];
        int[] raw = [.. ppq.Select(_ => 0x90 | (60 << 8) | (100 << 16))];

        var written = MidiFileRecorderNode.Save(path, ppq, raw, 120, resolution);

        var file = new MidiFile(written, false);
        Assert.Equal(resolution, file.DeltaTicksPerQuarterNote);
        var sequence = Load(written);
        Assert.Equal(ppq.Length, sequence.Count);
        for (int i = 0; i < ppq.Length; i++) Assert.InRange(Math.Abs(sequence.Ppq[i] - ppq[i]), 0, 0.5 / resolution + 1e-9);
    }

    [Fact]
    public void 低い分解能で同じtickになっても_録った順が保たれる()
    {
        var path = Path.Combine(_folder, "order.mid");
        // 96 分解能では、どちらも 96 tick (1 拍目)。ノートオフのあとのノートオンの打ち直し
        int off = 0x80 | (60 << 8), on = 0x90 | (60 << 8) | (100 << 16);

        var written = MidiFileRecorderNode.Save(path, [1.0, 1.002], [off, on], 120, 96);

        var sequence = Load(written);
        Assert.Equal([off, on], sequence.Raw);
    }

    [Fact]
    public void 分解能の設定は_選べる値以外なら標準の480になり_録り始めたときの値がそのテイクに使われる()
    {
        Assert.Equal(480, MidiFileRecorderNode.NormalizeResolution(100));
        Assert.Equal(1920, MidiFileRecorderNode.NormalizeResolution(1920));

        var path = Path.Combine(_folder, "setting.mid");
        using var recorder = new MidiFileRecorderNode(new JsonObject { ["path"] = path, ["armed"] = true, ["ticksPerQuarter"] = 960, ["followTransport"] = false });
        recorder.Prepare(new EngineFormat(Rate, 480));
        var ctx = new ProcessContext(0, 0, 1, 0, 480) { Frames = 480, SampleRate = Rate };
        ctx.Transport = new Transport { Tempo = 120, IsPlaying = false }.Begin();
        ctx.MidiInputs[0].Add(new MidiMessage(10, 0x90, 60, 100));
        recorder.Process(ctx);

        // 録っている途中に変えても、このテイクは 960 のまま
        recorder.TryApplySettings(new JsonObject { ["path"] = path, ["armed"] = false, ["ticksPerQuarter"] = 96 });

        Assert.Equal(960, new MidiFile(recorder.LastFile, false).DeltaTicksPerQuarterNote);

        // 範囲外の値は標準の分解能
        var other = Path.Combine(_folder, "setting2.mid");
        var written = MidiFileRecorderNode.Save(other, [0.0], [0x90 | (60 << 8) | (100 << 16)], 120, 100);
        Assert.Equal(480, new MidiFile(written, false).DeltaTicksPerQuarterNote);
    }

    [Fact]
    public void 録音の状態の文言は_録っているときだけ録音中と出し_それまでは待機中と出る()
    {
        var path = Path.Combine(_folder, "state.mid");
        using var recorder = new MidiFileRecorderNode(new JsonObject { ["path"] = path });
        Assert.Equal("停止中", recorder.Status);
        Assert.False(recorder.IsRecordingNow);

        // 録音をオンにしただけ (エンジンはまだ): 待機中
        recorder.TryApplySettings(new JsonObject { ["path"] = path, ["armed"] = true });
        Assert.StartsWith("待機中: エンジンを開始し、トランスポートを再生すると", recorder.Status);
        Assert.False(recorder.IsRecordingNow);

        // エンジンが動いても、トランスポートが止まっている間は待機中
        recorder.Prepare(new EngineFormat(Rate, 480));
        var transport = new Transport { Tempo = 120, IsPlaying = false };
        var ctx = new ProcessContext(0, 0, 1, 0, 480) { Frames = 480, SampleRate = Rate };
        ctx.Transport = transport.Begin();
        recorder.Process(ctx);
        Assert.Equal("待機中: トランスポートを再生すると録音します", recorder.Status);

        // 再生が始まった: 録音中。まだ MIDI が届いていない
        transport.IsPlaying = true;
        ctx.Transport = transport.Begin();
        recorder.Process(ctx);
        Assert.True(recorder.IsRecordingNow);
        Assert.StartsWith("● 録音中 0:00 / MIDI が届くのを待っています", recorder.Status);

        // MIDI が届いた: 個数が出る。1 秒分進むと 0:01
        ctx.MidiInputs[0].Add(new MidiMessage(0, 0x90, 60, 100));
        recorder.Process(ctx); // これで録ったフレームは 2 ブロック分
        ctx.MidiInputs[0].Clear();
        for (int i = 0; i < Rate / 480 - 2; i++) recorder.Process(ctx);
        Assert.Equal("● 録音中 0:01 / 1 個のイベント", recorder.Status);
    }

    [Fact]
    public void 録音の状態は_再生を止めると待機中に戻り_合わせない設定では動いているあいだ録音中()
    {
        var path = Path.Combine(_folder, "state2.mid");
        using var recorder = new MidiFileRecorderNode(new JsonObject { ["path"] = path, ["armed"] = true });
        recorder.Prepare(new EngineFormat(Rate, 480));
        var transport = new Transport { Tempo = 120, IsPlaying = true };
        var ctx = new ProcessContext(0, 0, 1, 0, 480) { Frames = 480, SampleRate = Rate };
        ctx.Transport = transport.Begin();
        recorder.Process(ctx);
        Assert.True(recorder.IsRecordingNow);

        transport.IsPlaying = false;
        ctx.Transport = transport.Begin();
        recorder.Process(ctx);
        Assert.False(recorder.IsRecordingNow);
        Assert.Equal("待機中: トランスポートを再生すると録音します", recorder.Status);

        // 録音を切ると、書いた結果が出る (録ったものがなければ、その旨)
        recorder.TryApplySettings(new JsonObject { ["path"] = path, ["armed"] = false });
        Assert.StartsWith("停止中", recorder.Status);

        // トランスポートに合わせない設定: 再生していなくても、動いていれば録音中
        using var free = new MidiFileRecorderNode(new JsonObject { ["path"] = path, ["armed"] = true, ["followTransport"] = false });
        Assert.False(free.IsRecordingNow); // エンジンが止まっている
        free.Prepare(new EngineFormat(Rate, 480));
        Assert.True(free.IsRecordingNow);
        free.OnEngineStopped();
        Assert.False(free.IsRecordingNow);
        Assert.StartsWith("待機中: エンジンを開始すると", free.Status);
    }

    [Theory]
    [InlineData(false, true, RecordTrigger.Off)]
    [InlineData(false, false, RecordTrigger.Off)]
    [InlineData(true, false, RecordTrigger.Always)]
    [InlineData(true, true, RecordTrigger.WhilePlaying)]
    public void 録音の指定は_armedとfollowTransportの組から決まる(bool armed, bool follow, RecordTrigger expected)
    {
        var trigger = RecordTriggers.From(armed, follow);

        Assert.Equal(expected, trigger);
        Assert.Equal(armed, trigger.IsArmed());
    }

    [Fact]
    public void 録音の指定を設定に書くと_録音しないときはfollowTransportを残し_ほかは値を決める()
    {
        Assert.False(RecordTrigger.Always.FollowTransport());
        Assert.True(RecordTrigger.WhilePlaying.FollowTransport());
        Assert.Null(RecordTrigger.Off.FollowTransport()); // 前の値を残す

        // 往復: 画面で選んだものが、保存して読み直しても同じ
        foreach (var trigger in new[] { RecordTrigger.Always, RecordTrigger.WhilePlaying })
            Assert.Equal(trigger, RecordTriggers.From(trigger.IsArmed(), trigger.FollowTransport()!.Value));
    }

    [Fact]
    public void 再生中だけ録るだけで_再生すると録り始める_録音するだけなら止まっていても録る()
    {
        var path = Path.Combine(_folder, "trigger.mid");
        // 「再生中だけ録る」: armed かつ follow (これだけで録音が始まる)
        using var whilePlaying = new MidiFileRecorderNode(new JsonObject { ["path"] = path, ["armed"] = RecordTrigger.WhilePlaying.IsArmed(), ["followTransport"] = RecordTrigger.WhilePlaying.FollowTransport()!.Value });
        whilePlaying.Prepare(new EngineFormat(Rate, 480));
        var transport = new Transport { Tempo = 120, IsPlaying = false };
        var ctx = new ProcessContext(0, 0, 1, 0, 480) { Frames = 480, SampleRate = Rate };
        ctx.Transport = transport.Begin();
        whilePlaying.Process(ctx);
        Assert.False(whilePlaying.IsRecordingNow);
        transport.IsPlaying = true;
        ctx.Transport = transport.Begin();
        whilePlaying.Process(ctx);
        Assert.True(whilePlaying.IsRecordingNow);

        // 「録音する」: 再生していなくても、動いていれば録る
        using var always = new MidiFileRecorderNode(new JsonObject { ["path"] = path, ["armed"] = true, ["followTransport"] = RecordTrigger.Always.FollowTransport()!.Value });
        always.Prepare(new EngineFormat(Rate, 480));
        Assert.True(always.IsRecordingNow);
    }

    [Fact]
    public void すでにあるファイルは上書きせず_番号を付けた名前へ書く()
    {
        var path = Path.Combine(_folder, "take.mid");
        File.WriteAllText(path, "前のテイク");

        var first = MidiFileRecorderNode.Save(path, [0.0], [0x90 | (60 << 8) | (100 << 16)], 120);
        var second = MidiFileRecorderNode.Save(path, [0.0], [0x90 | (60 << 8) | (100 << 16)], 120);

        Assert.Equal("前のテイク", File.ReadAllText(path));
        Assert.Equal("take (2).mid", Path.GetFileName(first));
        Assert.Equal("take (3).mid", Path.GetFileName(second));
    }

    [Fact]
    public void 止まっている間は録らず_何も録らなければファイルを作らない()
    {
        var path = Path.Combine(_folder, "none.mid");
        using var recorder = new MidiFileRecorderNode(new JsonObject { ["path"] = path, ["armed"] = true });
        recorder.Prepare(new EngineFormat(Rate, 480));
        var ctx = new ProcessContext(0, 0, 1, 0, 480) { Frames = 480, SampleRate = Rate };
        ctx.Transport = new Transport { Tempo = 120, IsPlaying = false }.Begin();
        ctx.MidiInputs[0].Add(new MidiMessage(0, 0x90, 60, 100));
        recorder.Process(ctx);

        recorder.TryApplySettings(new JsonObject { ["path"] = path, ["armed"] = false });

        Assert.False(File.Exists(path));
    }

    [Fact]
    public void エンジンが止まると_録ったものを書いて_次の再開では新しい録音になる()
    {
        var path = Path.Combine(_folder, "stop.mid");
        using var recorder = new MidiFileRecorderNode(new JsonObject { ["path"] = path, ["armed"] = true, ["followTransport"] = false });
        recorder.Prepare(new EngineFormat(Rate, 480));
        var ctx = new ProcessContext(0, 0, 1, 0, 480) { Frames = 480, SampleRate = Rate };
        ctx.Transport = new Transport { Tempo = 120, IsPlaying = false }.Begin();
        ctx.MidiInputs[0].Add(new MidiMessage(10, 0x90, 60, 100));
        recorder.Process(ctx);

        recorder.OnEngineStopped();

        Assert.True(File.Exists(path), recorder.Status);
        Assert.Equal(1, Load(path).Count);
    }

    // ---- 細工したファイル ----

    /// <summary>1 トラックの標準 MIDI ファイルを、トラックの中身のバイト列から作る (分解能を自由に決めるため、NAudio の書き出しを使わない)。</summary>
    string MakeRawFile(string name, byte[] trackBody, int ticksPerQuarter = 480)
    {
        byte[] body = [.. trackBody, 0x00, 0xFF, 0x2F, 0x00];
        byte[] bytes =
        [
            .. "MThd"u8, 0, 0, 0, 6, 0, 0, 0, 1, (byte)(ticksPerQuarter >> 8), (byte)ticksPerQuarter,
            .. "MTrk"u8, (byte)(body.Length >> 24), (byte)(body.Length >> 16), (byte)(body.Length >> 8), (byte)body.Length,
            .. body,
        ];
        var path = Path.Combine(_folder, name);
        File.WriteAllBytes(path, bytes);
        return path;
    }

    [Fact]
    public void 対にならないノートオンとノートオフが大量にあっても_読み込みに時間がかからない()
    {
        // ノートオン (音 60) を 2 万個並べたあと、対にならないノートオフ (音 61) を 2 万個並べる (ランニングステータスで約 120 KB)。
        // 以前は NAudio がノートオフのたびにノートオンの一覧を走査していたので、数秒かかった
        const int count = 20000;
        var body = new List<byte> { 0x00, 0x90, 60, 100 };
        for (var i = 1; i < count; i++) body.AddRange([0x00, 60, 100]);
        body.AddRange([0x00, 0x80, 61, 0]);
        for (var i = 1; i < count; i++) body.AddRange([0x00, 61, 0]);
        var path = MakeRawFile("crafted.mid", [.. body]);

        var watch = System.Diagnostics.Stopwatch.StartNew();
        var sequence = Load(path);
        watch.Stop();

        Assert.Equal(count * 2, sequence.Count);
        Assert.True(watch.ElapsedMilliseconds < 1000, $"{watch.ElapsedMilliseconds} ms");
    }

    [Fact]
    public void 同じ音のノートオンが重なったら_ノートオフは一番古いものと対になる()
    {
        var path = MakeRawFile("pair.mid", [0x00, 0x90, 60, 100, 0x10, 0x90, 60, 90, 0x10, 0x80, 60, 0, 0x10, 0x90, 60, 0]);

        var notes = new MidiFile(path, false).Events[0].OfType<NoteOnEvent>().Where(n => n.Velocity > 0).ToList();

        Assert.Equal(2, notes.Count);
        Assert.Equal(0x20, notes[0].OffEvent?.AbsoluteTime); // 先のノートオンは、先のノートオフと
        Assert.Equal(0x30, notes[1].OffEvent?.AbsoluteTime); // あとのノートオンは、ベロシティ 0 のノートオンと
    }

    [Fact]
    public void 分解能が0のファイルと_大きすぎるファイルは_読み込めないとする()
    {
        var zero = MakeRawFile("zero.mid", [0x00, 0x90, 60, 100], ticksPerQuarter: 0);
        Assert.Throws<InvalidDataException>(() => Load(zero));

        var large = Path.Combine(_folder, "large.mid");
        using (var stream = File.Create(large)) stream.SetLength(MidiSequence.MaxFileBytes + 1); // 大きさだけを見て断るので、中身は 0 のままでよい
        Assert.Throws<InvalidDataException>(() => Load(large));

        using var node = LoadedPlayer(zero);
        Assert.Contains("読み込めません", node.Status);
    }

    [Fact]
    public void 止めるよう頼まれていたら_読み込みをやめる()
    {
        var path = MakeFile("cancel.mid", (0, 0x90, 60, 100), (1, 0x80, 60, 0));

        Assert.ThrowsAny<OperationCanceledException>(() => MidiSequence.Load(path, new CancellationToken(canceled: true)));
    }
}
