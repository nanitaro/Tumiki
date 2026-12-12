// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Tumiki.Audio.Control;
using Tumiki.Audio.Nodes;
using Tumiki.Audio.Session;
using Tumiki.Core.Devices;
using Tumiki.Core.Graph;
using Tumiki.Core.Project;

namespace Tumiki.Tests;

/// <summary>外部操作 (OSC と MIDI の割り当て)。</summary>
public sealed class ExternalControlTests
{
    // ---- OSC のパケットを作る (テスト用) ----

    static byte[] PadString(string s)
    {
        var bytes = Encoding.UTF8.GetBytes(s + "\0");
        return [.. bytes, .. new byte[(4 - bytes.Length % 4) % 4]];
    }

    static byte[] Int(int v)
    {
        var b = new byte[4];
        BinaryPrimitives.WriteInt32BigEndian(b, v);
        return b;
    }

    static byte[] Float(float v)
    {
        var b = new byte[4];
        BinaryPrimitives.WriteSingleBigEndian(b, v);
        return b;
    }

    static byte[] Message(string address, string tags, params byte[][] args) =>
        [.. PadString(address), .. PadString(tags), .. args.SelectMany(a => a)];

    static byte[] Bundle(params byte[][] elements) =>
        [.. PadString("#bundle"), .. new byte[8], .. elements.SelectMany(e => Int(e.Length).Concat(e))];

    // ---- OSC のパーサ ----

    [Fact]
    public void メッセージの_各型の引数を読める()
    {
        var packet = Message("/test", ",ifsTFN", Int(-5), Float(1.5f), PadString("文字"));

        var m = Assert.Single(OscParser.Parse(packet));

        Assert.Equal("/test", m.Address);
        Assert.Equal<object?>([-5, 1.5f, "文字", true, false, null], m.Args);
        Assert.Equal(-5, m.Number(0));
        Assert.Equal(1.5, m.Number(1));
        Assert.Null(m.Number(2)); // 文字は数値ではない
        Assert.Equal(1, m.Number(3)); // true
        Assert.Null(m.Number(10));
    }

    [Fact]
    public void 引数のないメッセージと_型タグのない古い形式も読める()
    {
        Assert.Equal("/panic", Assert.Single(OscParser.Parse(Message("/panic", ","))).Address);
        Assert.Empty(Assert.Single(OscParser.Parse(PadString("/old"))).Args);
    }

    [Fact]
    public void バンドルの中の_複数のメッセージと入れ子を読める()
    {
        var inner = Bundle(Message("/c", ",i", Int(3)));
        var packet = Bundle(Message("/a", ",i", Int(1)), Message("/b", ",f", Float(2)), inner);

        var messages = OscParser.Parse(packet);

        Assert.Equal(["/a", "/b", "/c"], messages.Select(m => m.Address));
    }

    [Theory]
    [InlineData(new byte[0])]
    [InlineData(new byte[] { 1, 2, 3 })]
    [InlineData(new byte[] { (byte)'/', (byte)'a' })] // 文字列が終わらない
    public void 壊れたパケットは_落ちずに捨てる(byte[] packet)
    {
        Assert.Empty(OscParser.Parse(packet));
    }

    [Fact]
    public void 途中で切れた引数と_知らない型タグと_大きさの合わないバンドルは_捨てる()
    {
        var truncated = Message("/x", ",ii", Int(1)); // 2 つ目の int がない
        Assert.Empty(OscParser.Parse(truncated));

        Assert.Empty(OscParser.Parse(Message("/x", ",z", Int(1))));

        var badBundle = Bundle(Message("/a", ",i", Int(1)));
        badBundle[16 + 3] = 0x7F; // 要素の大きさを、実際より大きくする
        Assert.Empty(OscParser.Parse(badBundle));
    }

    [Fact]
    public void 先に読めた分は_壊れた後ろがあっても返す()
    {
        var packet = Bundle(Message("/ok", ",i", Int(1)), [(byte)'/', (byte)'b']);

        Assert.Equal(["/ok"], OscParser.Parse(packet).Select(m => m.Address));
    }

    [Fact]
    public void 一つのパケットから読むメッセージは_上限で打ち切る()
    {
        var elements = Enumerable.Range(0, OscParser.MaxMessagesPerPacket + 50)
            .Select(i => Message("/m" + i, ",i", Int(i))).ToArray();

        var messages = OscParser.Parse(Bundle(elements));

        Assert.Equal(OscParser.MaxMessagesPerPacket, messages.Count);
        Assert.Equal("/m0", messages[0].Address); // 先頭から読み、超えた分を捨てる
    }

    [Fact]
    public void 入れ子のバンドルを含めても_メッセージの合計が上限を超えない()
    {
        var inner = Bundle([.. Enumerable.Range(0, 200).Select(i => Message("/i", ",i", Int(i)))]);
        var packet = Bundle(inner, inner, inner);

        Assert.Equal(OscParser.MaxMessagesPerPacket, OscParser.Parse(packet).Count);
    }

    // ---- OSC のアドレス → 操作 ----

    static ControlCommand? Translate(string address, string tags = ",", params byte[][] args) =>
        OscMapping.Translate(Assert.Single(OscParser.Parse(Message(address, tags, args))));

    [Fact]
    public void アドレスから操作になる()
    {
        Assert.Equal(ControlKind.TransportPlay, Translate("/transport/play")!.Kind);
        Assert.Equal(ControlKind.TransportStop, Translate("/transport/stop", ",i", Int(1))!.Kind);
        Assert.Equal(ControlKind.TransportToggle, Translate("/transport/toggle")!.Kind);
        Assert.Equal(ControlKind.Panic, Translate("/panic")!.Kind);

        Assert.Equal(140, Translate("/tempo", ",f", Float(140))!.Value);
        Assert.Null(Translate("/tempo")); // 値がない

        Assert.Equal(2, Translate("/patch", ",i", Int(2))!.Value);
        Assert.Null(Translate("/patch", ",i", Int(-1)));

        var gain = Translate("/node/ボーカル/gain", ",f", Float(-6))!;
        Assert.Equal((ControlKind.Gain, "ボーカル", -6.0), (gain.Kind, gain.NodeName, gain.Value));
        Assert.Null(Translate("/node/x/gain")); // dB がない
    }

    [Fact]
    public void ミュートとバイパスは_引数なしで切り替え_あれば入れる切る()
    {
        Assert.Equal(ControlCommand.Toggle, Translate("/node/a/mute")!.Value);
        Assert.Equal(1, Translate("/node/a/mute", ",i", Int(1))!.Value);
        Assert.Equal(0, Translate("/node/a/mute", ",i", Int(0))!.Value);
        Assert.Equal(1, Translate("/node/a/bypass", ",T")!.Value);
        Assert.Equal(0, Translate("/node/a/bypass", ",F")!.Value);
        Assert.Equal(1, Translate("/node/a/mute", ",f", Float(0.7f))!.Value);
    }

    [Fact]
    public void ボタンは_離したとき_引数が0以下_は無視する()
    {
        Assert.Null(Translate("/transport/play", ",i", Int(0)));
        Assert.Null(Translate("/panic", ",f", Float(0)));
        Assert.NotNull(Translate("/panic", ",f", Float(1)));
    }

    [Theory]
    [InlineData(float.NaN)]
    [InlineData(float.PositiveInfinity)]
    [InlineData(float.NegativeInfinity)]
    public void NaNや無限大の引数は_どのアドレスでも捨てる(float value)
    {
        Assert.Null(Translate("/tempo", ",f", Float(value)));
        Assert.Null(Translate("/node/a/gain", ",f", Float(value)));
        Assert.Null(Translate("/node/a/mute", ",f", Float(value))); // 引数なし (切り替え) とも扱わない
        Assert.Null(Translate("/panic", ",f", Float(value))); // 押したとも扱わない
        Assert.Null(Translate("/patch", ",f", Float(value)));
        Assert.Null(OscParser.Parse(Message("/x", ",f", Float(value)))[0].Number(0));
    }

    [Fact]
    public void NaNの操作は_ゲインとテンポを変えず_保存できるまま()
    {
        using var session = new GraphSession();
        var gain = session.AddNode(GainNode.TypeId, 0, 0);
        session.Engine.Transport.Tempo = 130;

        Assert.False(session.ControlNode(ControlKind.Gain, gain.Id, double.NaN));
        Assert.False(session.ControlNode(ControlKind.Tempo, Guid.Empty, double.NaN));
        session.Engine.Transport.Tempo = double.NaN; // 外部操作の外 (クロックの追従など) から来ても、捨てる

        Assert.Equal(0, NodeSettings.GetDouble(gain.Settings, "gainDb", 0));
        Assert.Equal(130, session.Engine.Transport.Tempo);
        Assert.Contains("\"tempo\": 130", session.Save().ToJson()); // 例外にならない
    }

    [Theory]
    [InlineData("/unknown")]
    [InlineData("/node/a")]
    [InlineData("/node/a/volume")]
    [InlineData("/transport")]
    [InlineData("/")]
    public void 知らないアドレスは_何もしない(string address)
    {
        Assert.Null(Translate(address));
    }

    // ---- MIDI の割り当て ----

    static ControlBinding Binding(ControlKind kind, int cc = 7, int channel = 0, ControlSource source = ControlSource.Cc) =>
        new() { Kind = kind, Number = cc, Channel = channel, Source = source, NodeId = Guid.NewGuid(), Min = -60, Max = 0 };

    [Fact]
    public void CCの値は_ゲインの範囲に割り当てる()
    {
        var b = Binding(ControlKind.Gain);

        Assert.Equal(-60, MidiControlMapper.Map(b, 0xB0, 7, 0)!.Value);
        Assert.Equal(0, MidiControlMapper.Map(b, 0xB0, 7, 127)!.Value);
        Assert.Equal(-60 + 64 / 127.0 * 60, MidiControlMapper.Map(b, 0xB0, 7, 64)!.Value, 6);
        Assert.Equal(b.NodeId, MidiControlMapper.Map(b, 0xB0, 7, 10)!.NodeId);
    }

    [Fact]
    public void チャンネルと番号と種類が違うものは_無視する()
    {
        var b = Binding(ControlKind.Gain, cc: 7, channel: 3);

        Assert.Null(MidiControlMapper.Map(b, 0xB0, 7, 100)); // チャンネル 1 (指定は 3)
        Assert.NotNull(MidiControlMapper.Map(b, 0xB2, 7, 100)); // チャンネル 3
        Assert.Null(MidiControlMapper.Map(b, 0xB2, 8, 100)); // 番号が違う
        Assert.Null(MidiControlMapper.Map(b, 0x92, 7, 100)); // ノート (CC の割り当てには合わない)
        Assert.Null(MidiControlMapper.Map(b, 0xF8, 7, 100)); // クロックなど
        Assert.NotNull(MidiControlMapper.Map(Binding(ControlKind.Gain, channel: 0), 0xBF, 7, 1)); // 0 = どのチャンネルも
    }

    [Fact]
    public void ミュートは_切り替えなら押したときだけ_押している間だけなら値で決まる()
    {
        var toggle = Binding(ControlKind.Mute);
        toggle.Toggle = true;
        Assert.Equal(ControlCommand.Toggle, MidiControlMapper.Map(toggle, 0xB0, 7, 127)!.Value);
        Assert.Null(MidiControlMapper.Map(toggle, 0xB0, 7, 0)); // 離したときは何もしない

        var hold = Binding(ControlKind.Mute);
        hold.Toggle = false;
        Assert.Equal(1, MidiControlMapper.Map(hold, 0xB0, 7, 100)!.Value);
        Assert.Equal(0, MidiControlMapper.Map(hold, 0xB0, 7, 10)!.Value);
    }

    [Fact]
    public void ノートは_オンを押した_オフとベロシティ0を離したとして_ボタンになる()
    {
        var panic = Binding(ControlKind.Panic, cc: 60, source: ControlSource.Note);
        Assert.NotNull(MidiControlMapper.Map(panic, 0x90, 60, 100));
        Assert.Null(MidiControlMapper.Map(panic, 0x90, 60, 0));
        Assert.Null(MidiControlMapper.Map(panic, 0x80, 60, 64));

        var patch = Binding(ControlKind.Patch, cc: 61, source: ControlSource.Note);
        patch.PatchIndex = 3;
        Assert.Equal(3, MidiControlMapper.Map(patch, 0x90, 61, 100)!.Value);

        var play = Binding(ControlKind.TransportToggle, cc: 62);
        Assert.NotNull(MidiControlMapper.Map(play, 0xB0, 62, 127));
        Assert.Null(MidiControlMapper.Map(play, 0xB0, 62, 20));
    }

    // ---- 窓口 (貯めて、まとめて適用) ----

    static readonly MidiDeviceRef s_device = new(MidiApi.WinMM, "dev1", "テスト用");

    [Fact]
    public void MIDIの割り当ては_リングから操作になり_ゲインは最後の値だけになる()
    {
        var applied = new List<ControlCommand>();
        using var hub = new ExternalControl(c => { applied.Add(c); return true; });
        var binding = Binding(ControlKind.Gain);
        binding.Device = s_device;
        hub.Configure(new ControlSettings { Bindings = [binding] });
        var ring = hub.AddRing(s_device);

        foreach (var v in new byte[] { 10, 50, 127 }) ring.TryWrite(new MidiControlEvent(0xB0, 7, v));
        var count = hub.Pump();

        Assert.Equal(1, count);
        Assert.Equal(0, Assert.Single(applied).Value); // 127 → 最大
    }

    [Fact]
    public void OSCの未処理の操作は_上限を超えると捨てて_数える()
    {
        var applied = new List<ControlCommand>();
        using var hub = new ExternalControl(c => { applied.Add(c); return true; });

        for (var i = 0; i < ExternalControl.MaxPendingOsc + 10; i++) hub.Enqueue(new ControlCommand(ControlKind.PatchNext));

        Assert.Equal(10, hub.OscDropped);
        // 取り出すたびに空きができる。捨てたあとも、また受け付ける
        hub.Pump();
        hub.Enqueue(new ControlCommand(ControlKind.Panic));
        Assert.Equal(10, hub.OscDropped);
    }

    [Fact]
    public void Pumpが一度に取り出すOSCの操作は_上限までで_残りは次に回る()
    {
        var applied = new List<ControlCommand>();
        using var hub = new ExternalControl(c => { applied.Add(c); return true; });
        var total = ExternalControl.MaxOscPerPump * 2 + 5;
        for (var i = 0; i < total; i++) hub.Enqueue(new ControlCommand(ControlKind.PatchNext)); // 統合されない種類

        Assert.Equal(ExternalControl.MaxOscPerPump, hub.Pump());
        Assert.Equal(ExternalControl.MaxOscPerPump, hub.Pump());
        Assert.Equal(5, hub.Pump());
        Assert.Equal(0, hub.Pump());
        Assert.Equal(total, applied.Count);
    }

    [Fact]
    public void 別のデバイスの_同じCCは_割り当てに合わない()
    {
        var applied = new List<ControlCommand>();
        using var hub = new ExternalControl(c => { applied.Add(c); return true; });
        var binding = Binding(ControlKind.Panic);
        binding.Device = s_device;
        hub.Configure(new ControlSettings { Bindings = [binding] });
        var other = hub.AddRing(new MidiDeviceRef(MidiApi.WinMM, "dev2", "別のデバイス"));

        other.TryWrite(new MidiControlEvent(0xB0, 7, 127));
        hub.Pump();

        Assert.Empty(applied);
    }

    [Fact]
    public void ラーンを頼むと_次のCCを覚えて_操作にはしない()
    {
        var applied = new List<ControlCommand>();
        using var hub = new ExternalControl(c => { applied.Add(c); return true; });
        var binding = Binding(ControlKind.Panic, cc: 20);
        binding.Device = s_device;
        hub.Configure(new ControlSettings { Bindings = [binding] });
        var ring = hub.AddRing(s_device);
        (MidiDeviceRef Device, int Channel, ControlSource Source, int Number)? learned = null;
        hub.BeginLearn((d, ch, src, n) => learned = (d, ch, src, n));

        ring.TryWrite(new MidiControlEvent(0xB2, 20, 127)); // 割り当てに合う CC だが、ラーン中なので、覚えるだけ
        hub.Pump();

        Assert.Equal((s_device, 3, ControlSource.Cc, 20), learned);
        Assert.Empty(applied);
        Assert.False(hub.IsLearning);

        // 覚えたあとは、ふつうに動く
        ring.TryWrite(new MidiControlEvent(0xB0, 20, 127));
        hub.Pump();
        Assert.Single(applied);
    }

    [Fact]
    public void ノートオフや_CC以外は_ラーンしない()
    {
        using var hub = new ExternalControl(_ => true);
        hub.Configure(new ControlSettings());
        var ring = hub.AddRing(s_device);
        var learned = false;
        hub.BeginLearn((_, _, _, _) => learned = true);

        ring.TryWrite(new MidiControlEvent(0x80, 60, 0));
        ring.TryWrite(new MidiControlEvent(0x90, 60, 0));
        hub.Pump();

        Assert.False(learned);
        Assert.True(hub.IsLearning);
    }

    [Fact]
    public void リングがいっぱいなら_新しいものを捨てて_落ちない()
    {
        var ring = new MidiControlRing();
        var written = 0;
        while (ring.TryWrite(new MidiControlEvent(0xB0, 1, 1))) written++;

        Assert.True(written > 100);
        Assert.False(ring.TryWrite(new MidiControlEvent(0xB0, 1, 1)));
        Assert.True(ring.TryRead(out _));
        Assert.True(ring.TryWrite(new MidiControlEvent(0xB0, 1, 1))); // 読んだら、また書ける
    }

    // ---- セッションへの反映 (OSC を、本物の UDP で) ----

    static void SendUdp(int port, byte[] packet)
    {
        using var client = new UdpClient();
        client.Send(packet, packet.Length, new IPEndPoint(IPAddress.Loopback, port));
    }

    /// <summary>条件が成り立つまで、Pump しながら待つ (UDP の到着は、少し遅れるため)。</summary>
    static bool PumpUntil(GraphSession session, Func<bool> condition, int timeoutMs = 3000)
    {
        // 条件は、1 回ごとに 1 度だけ調べる (調べると値を受け取って消えるものがあるため。最後に調べ直さない)
        var end = Environment.TickCount64 + timeoutMs;
        while (true)
        {
            if (condition()) return true;
            if (Environment.TickCount64 >= end) return false;
            session.PumpControl();
            Thread.Sleep(10);
        }
    }

    [Fact]
    public void OSCの受信を_始めてすぐ止めることをくり返しても_落ちない()
    {
        // 止める瞬間と受信が重なると、受信スレッドの未処理の例外で、プロセスごと落ちていた。
        // 元に戻ると、このテストの失敗ではなく、テストのプロセスが途中で終わる形で表れる
        for (int i = 0; i < 5000; i++)
        {
            using var receiver = new OscReceiver(0, _ => { });
        }
    }

    [Fact]
    public void OSCで_ノードを名前で操作できる_空白は下線に読み替える()
    {
        using var session = new GraphSession();
        var node = session.AddNode(GainNode.TypeId, 0, 0);
        session.RenameNode(node.Id, "Vocal Gain");
        session.SetControl(new ControlSettings { OscEnabled = true, OscPort = 0 });
        Assert.True(session.ExternalControl.OscListening, session.ExternalControl.OscError);
        var port = session.ExternalControl.OscActivePort;

        SendUdp(port, Message("/node/Vocal_Gain/mute", ",i", Int(1)));
        Assert.True(PumpUntil(session, () => node.Mode == NodeMode.Mute));

        SendUdp(port, Message("/node/vocal_gain/mute", ",")); // 引数なし = 切り替え (大文字小文字は区別しない)
        Assert.True(PumpUntil(session, () => node.Mode == NodeMode.Normal));

        SendUdp(port, Message("/node/Vocal_Gain/gain", ",f", Float(-6.0f)));
        Assert.True(PumpUntil(session, () => Math.Abs(NodeSettings.GetDouble(node.Settings, "gainDb", 0) + 6) < 0.01));

        Assert.Equal("/node/Vocal_Gain/gain", session.ExternalControl.LastOscAddress);
        Assert.True(session.History.IsModified); // 外部の操作でも、変更ありの印が付く
    }

    [Fact]
    public void OSCで_テンポと再生とパッチを操作できる_ないノードや知らないアドレスは何もしない()
    {
        using var session = new GraphSession();
        session.SetControl(new ControlSettings { OscEnabled = true, OscPort = 0 });
        var port = session.ExternalControl.OscActivePort;

        SendUdp(port, Message("/tempo", ",f", Float(140)));
        Assert.True(PumpUntil(session, () => Math.Abs(session.Engine.Transport.Tempo - 140) < 0.01));

        SendUdp(port, Message("/transport/play", ","));
        Assert.True(PumpUntil(session, () => session.Engine.Transport.IsPlaying));
        SendUdp(port, Message("/transport/toggle", ","));
        Assert.True(PumpUntil(session, () => !session.Engine.Transport.IsPlaying));

        SendUdp(port, Message("/patch", ",i", Int(2)));
        Assert.True(PumpUntil(session, () => session.TakePatchRequest() == 2));
        Assert.Equal(-1, session.TakePatchRequest()); // 受け取ったら、なくなる

        // ないノード、知らないアドレス、壊れたパケットは、無視して、落ちない
        SendUdp(port, Message("/node/いない/mute", ",i", Int(1)));
        SendUdp(port, Message("/unknown", ","));
        SendUdp(port, [1, 2, 3]);
        SendUdp(port, Message("/panic", ","));
        Assert.True(PumpUntil(session, () => session.ExternalControl.LastOscAddress == "/panic"));
        Assert.Equal(140, session.Engine.Transport.Tempo, 2);
    }

    [Fact]
    public void ゲインは_ゲインノードだけに効き_範囲の外は丸める()
    {
        using var session = new GraphSession();
        var gain = session.AddNode(GainNode.TypeId, 0, 0);
        var mixer = session.AddNode(MixerNode.TypeId, 100, 0);
        session.RenameNode(gain.Id, "G");
        session.RenameNode(mixer.Id, "G"); // 同じ名前の、ゲインではないノード
        var before = mixer.Settings.ToJsonString();
        session.SetControl(new ControlSettings { OscEnabled = true, OscPort = 0 });

        SendUdp(session.ExternalControl.OscActivePort, Message("/node/G/gain", ",f", Float(99)));
        Assert.True(PumpUntil(session, () => NodeSettings.GetDouble(gain.Settings, "gainDb", 0) > 11));

        Assert.Equal(12, NodeSettings.GetDouble(gain.Settings, "gainDb", 0)); // +12 dB に丸める
        Assert.Equal(before, mixer.Settings.ToJsonString()); // ミキサーには効かない
    }

    [Fact]
    public void OSCは_既定ではこのパソコンの中からだけ受け取り_設定でネットワークにも開く()
    {
        using var session = new GraphSession();

        session.SetControl(new ControlSettings { OscEnabled = true, OscPort = 0 });
        Assert.True(session.ExternalControl.OscListening);
        Assert.True(session.ExternalControl.OscLoopbackOnly);

        session.SetControl(new ControlSettings { OscEnabled = true, OscPort = 0, OscAllowRemote = true });
        Assert.True(session.ExternalControl.OscListening);
        Assert.False(session.ExternalControl.OscLoopbackOnly);
    }

    [Fact]
    public void OSCは_ポートが使われていたら_理由を出し_設定を切ると閉じる()
    {
        using var first = new GraphSession();
        first.SetControl(new ControlSettings { OscEnabled = true, OscPort = 0 });
        var port = first.ExternalControl.OscActivePort;

        using var second = new GraphSession();
        second.SetControl(new ControlSettings { OscEnabled = true, OscPort = port });

        Assert.False(second.ExternalControl.OscListening);
        Assert.Contains(port.ToString(), second.ExternalControl.OscError);

        first.SetControl(new ControlSettings { OscEnabled = false });
        Assert.False(first.ExternalControl.OscListening);
        Assert.Null(first.ExternalControl.OscError);
    }

    // ---- 保存 ----

    [Fact]
    public void 外部操作の設定は_保存して読み戻せ_古いファイルは何も割り当てない()
    {
        using var session = new GraphSession();
        var node = session.AddNode(GainNode.TypeId, 0, 0);
        session.SetControl(new ControlSettings
        {
            OscEnabled = false,
            OscPort = 9100,
            Bindings = [new ControlBinding { Device = s_device, Channel = 2, Source = ControlSource.Note, Number = 40, Kind = ControlKind.Mute, NodeId = node.Id, Toggle = false }],
        });

        var json = session.Save().ToJson();
        var restored = ProjectDocument.FromJson(json).Control;

        Assert.Equal(9100, restored.OscPort);
        var b = Assert.Single(restored.Bindings);
        Assert.Equal((s_device, 2, ControlSource.Note, 40, ControlKind.Mute, node.Id, false), (b.Device, b.Channel, b.Source, b.Number, b.Kind, b.NodeId, b.Toggle));

        // 「control」の項目がない古いファイルは、何も割り当てない
        var old = ProjectDocument.FromJson("{ \"version\": 1 }");
        Assert.Empty(old.Control.Bindings);
        Assert.False(old.Control.OscEnabled);
    }
}
