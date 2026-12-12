// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;
using NAudio.SoundFile;
using NAudio.Wave;
using Tumiki.Audio.Engine;
using Tumiki.Audio.Nodes;
using Tumiki.Audio.Session;
using Tumiki.Core.Graph;
using Tumiki.Core.Project;

namespace Tumiki.Tests;

public sealed class SoundFontNodeTests : IDisposable
{
    const int Rate = 48000, Block = 480;
    readonly string _folder = Path.Combine(AppContext.BaseDirectory, "SoundFontTests-" + Guid.NewGuid().ToString("N"));
    public SoundFontNodeTests() { Directory.CreateDirectory(_folder); NodeFactoryContext.SampleRate = Rate; }
    public void Dispose()
    {
        if (Path.GetFullPath(_folder).StartsWith(AppContext.BaseDirectory, StringComparison.OrdinalIgnoreCase))
            Directory.Delete(_folder, recursive: true);
    }

    string Wave()
    {
        var path = Path.Combine(_folder, "sample.wav");
        if (File.Exists(path)) return path;
        using var writer = new WaveFileWriter(path, WaveFormat.CreateIeeeFloatWaveFormat(Rate, 2));
        var audio = new float[Rate * 2];
        for (int i = 0; i < Rate; i++)
        {
            audio[i * 2] = 0.4f * MathF.Sin(2 * MathF.PI * 440 * i / Rate);
            audio[i * 2 + 1] = audio[i * 2] * 0.25f;
        }
        writer.WriteSamples(audio, 0, audio.Length);
        return path;
    }

    string Sfz(string? text = null)
    {
        Wave();
        var path = Path.Combine(_folder, "test.sfz");
        File.WriteAllText(path, text ?? "<region> sample=sample.wav key=60 loop_mode=loop_continuous ampeg_release=0.02 effect1=60 effect2=30");
        return path;
    }

    SoundFontNode Node(string path, JsonObject? settings = null)
    {
        settings ??= [];
        settings["path"] = path;
        var node = new SoundFontNode(settings);
        Assert.Null(node.Error);
        node.Prepare(new(Rate, Block));
        return node;
    }

    static ProcessContext Context() => new(0, 2, 1, 0, Block) { Frames = Block, SampleRate = Rate };
    static double Energy(ProcessContext c) => c.AudioOutputs.Sum(ch => ch.Sum(s => (double)s * s));
    static void Next(SoundFontNode node, ProcessContext c, params MidiMessage[] messages)
    {
        c.MidiInputs[0].Clear();
        foreach (var m in messages) c.MidiInputs[0].Add(m);
        node.Process(c);
    }

    [Theory]
    [InlineData("wav")]
    [InlineData("sfz")]
    [InlineData("sf2")]
    public void 対応する音源が発音し_MIDIのない次のブロックでも鳴る(string format)
    {
        var path = format switch { "wav" => Wave(), "sfz" => Sfz(), _ => Sf2() };
        using var node = Node(path);
        var c = Context();
        Next(node, c, new MidiMessage(0, 0x90, 60, 100));
        Assert.True(Energy(c) > 0.001);
        Next(node, c);
        Assert.True(Energy(c) > 0.001);
        Assert.All(c.AudioOutputs.SelectMany(x => x), x => Assert.True(float.IsFinite(x)));
        Assert.Equal(3, node.Ports.Count);
        Assert.False(node.SupportsBypass);
        if (format != "sf2")
        {
            var l = c.AudioOutputs[0].Sum(s => s * s);
            var r = c.AudioOutputs[1].Sum(s => s * s);
            Assert.True(l > r * 2); // ステレオの左右を取り違えたりモノラル化しない
        }
    }

    [Fact]
    public void MIDIのオフセットと同時刻の順序を守る()
    {
        using var node = Node(Wave());
        var c = Context();
        // あえて時刻順にしない。同時刻の CC とノートの順序も必要。
        Next(node, c, new MidiMessage(240, 0x90, 60, 100), new MidiMessage(0, 0xb0, 7, 0), new MidiMessage(240, 0xb0, 7, 127));
        Assert.All(c.AudioOutputs[0].Take(240), x => Assert.Equal(0, x));
        Assert.Contains(c.AudioOutputs[0].Skip(240), x => Math.Abs(x) > 0.001);

        node.OnEngineStopped();
        Next(node, c, new MidiMessage(0, 0xb0, 7, 0), new MidiMessage(240, 0xb0, 7, 127), new MidiMessage(240, 0x90, 60, 100));
        Assert.True(Energy(c) > 0.001);
    }

    [Fact]
    public void 全16チャンネルで発音し_サステインと速度0のノートオフを扱う()
    {
        using var node = Node(Sfz());
        var c = Context();
        for (int ch = 0; ch < 16; ch++) Next(node, c, new MidiMessage(0, (byte)(0x90 + ch), 60, 100));
        Assert.Equal(16, node.ActiveVoiceCount);
        Next(node, c, new MidiMessage(0, 0xb0, 64, 127), new MidiMessage(0, 0x90, 60, 0));
        Assert.Equal(16, node.ActiveVoiceCount);
        Next(node, c, new MidiMessage(0, 0xb0, 64, 0));
        for (int i = 0; i < 15; i++) Next(node, c);
        Assert.Equal(15, node.ActiveVoiceCount);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void パニックと停止で保持音と残響が消え_次の音は鳴る(bool stopped)
    {
        using var node = Node(Sfz());
        var c = Context();
        Next(node, c, new MidiMessage(0, 0x90, 60, 100), new MidiMessage(0, 0xb0, 64, 127));
        for (int i = 0; i < 20; i++) Next(node, c);
        if (stopped) node.OnEngineStopped(); else node.Panic();
        Next(node, c);
        Assert.Equal(0, node.ActiveVoiceCount);
        Assert.Equal(0, Energy(c));
        Next(node, c, new MidiMessage(0, 0x90, 60, 100));
        Assert.True(Energy(c) > 0.001);
        Next(node, c, new MidiMessage(0, 0x80, 60, 0));
        for (int i = 0; i < 15; i++) Next(node, c);
        Assert.Equal(0, node.ActiveVoiceCount); // パニック前のサステインは残さない
    }

    [Fact]
    public void プリセット一覧はバンクとプログラム順で_音源を再読込せず参照できる()
    {
        var path = Sf2(multitimbral: true);
        using var node = Node(path);
        Assert.True(node.HasCatalog);
        Assert.Equal(SoundFontCatalogKind.Presets, node.CatalogKind);
        Assert.Equal("プリセット一覧", node.CatalogTitle);
        Assert.Equal(path, node.SourcePath);
        Assert.Collection(node.Presets,
            p => { Assert.Equal(0, p.Bank); Assert.Equal(0, p.Program); Assert.Equal("Preset0", p.Name); },
            p => { Assert.Equal(0, p.Bank); Assert.Equal(1, p.Program); Assert.Equal("Preset2", p.Name); },
            p => { Assert.Equal(8, p.Bank); Assert.Equal(0, p.Program); Assert.Equal("Preset1", p.Name); },
            p => { Assert.Equal(128, p.Bank); Assert.Equal("ドラム", p.Kind); });
        File.Delete(path);
        Assert.Equal(4, node.Presets.Count);
        Assert.Empty(node.Regions);
        Assert.Contains("Preset1", node.Presets[2].SearchText);
    }

    [Fact]
    public void SFZ構成一覧は継承とノートオフセットを反映し_欠落と無効領域も区別する()
    {
        var path = Sfz("<control> note_offset=1 octave_offset=1 set_cc1=32\n" +
            "<global> lovel=20 hivel=100\n" +
            "<group> lokey=c4 hikey=d4 sw_lokey=c2 sw_hikey=d2 sw_last=c2 sw_default=c2 locc1=16 hicc1=64 seq_length=2\n" +
            "<region> sample=sample.wav seq_position=1\n" +
            "<region> sample=missing.wav seq_position=2\n" +
            "<region> sample=sample.wav end=-1");
        using var node = Node(path);
        Assert.True(node.HasCatalog);
        Assert.Equal(SoundFontCatalogKind.Regions, node.CatalogKind);
        Assert.Equal(3, node.Regions.Count);
        var region = node.Regions[0];
        Assert.Equal(1, region.Number);
        Assert.Equal(47, region.LowKey);
        Assert.Equal(49, region.HighKey);
        Assert.Equal(20, region.LowVelocity);
        Assert.Equal(100, region.HighVelocity);
        Assert.Contains("選択 23", region.Keyswitch);
        Assert.Contains("CC1=16～64", region.Conditions);
        Assert.Contains("順番 1/2", region.Conditions);
        Assert.Contains("lovel=20", region.Detail);
        Assert.Equal("サンプル読込済み", region.Status);
        Assert.Equal("サンプル読込失敗", node.Regions[1].Status);
        Assert.Equal("無効 (end=-1)", node.Regions[2].Status);
        Assert.Contains("CC1=32", node.CatalogDescription);
        Assert.Contains("再生可能: 1 領域 / 定義: 3 領域", node.CatalogDescription);
        File.Delete(path);
        Assert.Equal(3, node.Regions.Count);
    }

    [Fact]
    public void WAVや読込失敗では一覧を出さない()
    {
        using var wave = Node(Wave());
        Assert.False(wave.HasCatalog);
        using var missing = new SoundFontNode(new() { ["path"] = Path.Combine(_folder, "missing.sf2") });
        Assert.False(missing.HasCatalog);
        Assert.Empty(missing.Presets);
        Assert.Empty(missing.Regions);
    }

    [Fact]
    public void 欠落サンプルは警告になり_全領域が欠落した音源はエラーになる()
    {
        using var partial = Node(Sfz("<region> sample=sample.wav\n<region> sample=missing.flac"));
        Assert.Contains("missing.flac", partial.Warning);
        using var empty = new SoundFontNode(new() { ["path"] = Sfz("<region> sample=missing.flac") });
        Assert.NotNull(empty.Error);
        var c = Context();
        empty.Process(c);
        Assert.Equal(0, Energy(c));
        using var bad = new SoundFontNode(new() { ["path"] = Path.Combine(_folder, "missing.sf2") });
        Assert.NotNull(bad.Error);
        Assert.False(bad.SizeLimitExceeded);
    }

    [Theory]
    [InlineData("gm")]
    [InlineData("gm2")]
    [InlineData("gs")]
    [InlineData("mode1")]
    [InlineData("xg")]
    public void SysEx初期化は受信位置で残響と発音を消し_後続ノートは発音する(string kind)
    {
        using var node = Node(Sfz());
        var c = Context();
        Next(node, c, new MidiMessage(0, 0x90, 60, 100), new MidiMessage(0, 0xb0, 64, 127));
        for (int i = 0; i < 20; i++) Next(node, c);
        c.MidiInputs[0].Clear();
        int index = MidiResetNode.IndexOf(kind);
        var reset = MidiResetNode.Build(index, MidiResetNode.Kinds[index].DefaultDeviceId);
        c.MidiInputs[0].AddSysEx(240, reset);
        node.Process(c);
        Assert.Contains(c.AudioOutputs[0].Take(240), x => Math.Abs(x) > 0.001);
        Assert.All(c.AudioOutputs.SelectMany(ch => ch.Skip(240)), x => Assert.Equal(0, x));
        Assert.Equal(0, node.ActiveVoiceCount);

        c.MidiInputs[0].Clear();
        c.MidiInputs[0].AddSysEx(0, reset);
        c.MidiInputs[0].Add(new(0, 0x90, 60, 100));
        c.MidiInputs[0].Add(new(240, 0x80, 60, 0));
        node.Process(c);
        Assert.True(Energy(c) > 0.001);
        for (int i = 0; i < 15; i++) Next(node, c);
        Assert.Equal(0, node.ActiveVoiceCount); // サステインが初期化された
    }

    [Fact]
    public void SysEx初期化と手動初期化で音色とドラム設定を区別し_設定は書き換えない()
    {
        var path = Sf2(multitimbral: true);
        var settings = new JsonObject
        {
            ["path"] = path, ["percussionChannel"] = -1, ["gsXgDrums"] = false,
            ["channels"] = new JsonArray(new JsonObject { ["bank"] = 8, ["program"] = 0 }),
        };
        var saved = settings.DeepClone();
        using var node = Node(path, settings);
        var c = Context();
        Next(node, c, new MidiMessage(0, 0x90, 60, 100));
        for (int i = 0; i < 5; i++) Next(node, c);
        double configured = Energy(c);

        c.MidiInputs[0].Clear();
        c.MidiInputs[0].AddSysEx(0, MidiResetNode.Build(0, 0x7f));
        c.MidiInputs[0].Add(new(0, 0x90, 60, 100));
        node.Process(c);
        for (int i = 0; i < 5; i++) Next(node, c);
        Assert.True(Energy(c) > configured * 2);
        // GM 初期化後の Ch 10 は、プログラム1でもドラム0へフォールバックする。
        node.Initialize(engineRunning: false);
        Next(node, c, new MidiMessage(0, 0xc9, 1, 0), new MidiMessage(0, 0x99, 60, 100));
        for (int i = 0; i < 5; i++) Next(node, c);
        double melodic = Energy(c);
        c.MidiInputs[0].Clear();
        c.MidiInputs[0].AddSysEx(0, MidiResetNode.Build(0, 0x7f));
        c.MidiInputs[0].Add(new(0, 0xc9, 1, 0));
        c.MidiInputs[0].Add(new(0, 0x99, 60, 100));
        node.Process(c);
        for (int i = 0; i < 5; i++) Next(node, c);
        Assert.True(Energy(c) > melodic * 2);

        node.Initialize(engineRunning: true);
        Next(node, c, new MidiMessage(0, 0x90, 60, 100));
        for (int i = 0; i < 5; i++) Next(node, c);
        Assert.InRange(Energy(c) / configured, 0.99, 1.01);
        Assert.True(JsonNode.DeepEquals(saved, settings));
    }

    [Fact]
    public void 初期化はSFZのキースイッチとラウンドロビンと初期CCを復元する()
    {
        var path = Sfz("<control> set_cc7=80\n<group> key=60 locc7=80 hicc7=80 sw_lokey=24 sw_hikey=25 sw_default=24 loop_mode=loop_continuous\n" +
            "<region> sample=sample.wav sw_last=24 seq_length=2 seq_position=1 volume=-12\n" +
            "<region> sample=sample.wav sw_last=24 seq_length=2 seq_position=2\n" +
            "<region> sample=sample.wav sw_last=25 volume=-24");
        using var node = Node(path);
        var c = Context();
        Next(node, c, new MidiMessage(0, 0x90, 60, 100));
        double initial = Energy(c);
        Next(node, c, new MidiMessage(0, 0x90, 25, 100), new MidiMessage(0, 0xb0, 7, 0));
        File.Delete(path);
        File.Delete(Path.Combine(_folder, "sample.wav")); // 初期化でファイルを読み直さない
        node.Initialize(engineRunning: false);
        Assert.Equal(0, node.ActiveVoiceCount);
        Next(node, c, new MidiMessage(0, 0x90, 60, 100));
        Assert.InRange(Energy(c) / initial, 0.999, 1.001);

        c.MidiInputs[0].Clear();
        c.MidiInputs[0].AddSysEx(0, MidiResetNode.Build(0, 0x7f));
        c.MidiInputs[0].Add(new(0, 0x90, 60, 100));
        node.Process(c);
        Assert.Equal(0, Energy(c)); // SysEx は CC7=127 に戻すため、CC7=80 のゲートには入らない
    }

    [Fact]
    public void 不正または対象外のSysExでは初期化しない()
    {
        foreach (var kind in new[] { "gm", "gm2", "gs", "mode1", "xg" })
        {
            int index = MidiResetNode.IndexOf(kind);
            var data = MidiResetNode.Build(index, MidiResetNode.Kinds[index].DefaultDeviceId);
            Assert.True(SoundFontNode.IsResetSysEx(data));
            data[2] = kind == "xg" ? (byte)0x1f : (byte)0x01;
            Assert.True(SoundFontNode.IsResetSysEx(data));
            Assert.False(SoundFontNode.IsResetSysEx(data.AsSpan(0, data.Length - 1)));
            data[^1] = 0;
            Assert.False(SoundFontNode.IsResetSysEx(data));
        }
        var gs = MidiResetNode.Build(MidiResetNode.IndexOf("gs"), 0x10); gs[9] ^= 1;
        Assert.False(SoundFontNode.IsResetSysEx(gs));
        Assert.False(SoundFontNode.IsResetSysEx([0xf0, 0x7e, 0x7f, 9, 2, 0xf7])); // GM SYSTEM OFF は対象外
        Assert.False(SoundFontNode.IsResetSysEx(MidiResetNode.Build(MidiResetNode.IndexOf("mode2"), 0x10)));
        using var node = Node(Sfz());
        var c = Context();
        Next(node, c, new MidiMessage(0, 0x90, 60, 100));
        c.MidiInputs[0].Clear(); c.MidiInputs[0].AddSysEx(0, gs); node.Process(c);
        Assert.True(Energy(c) > 0.001);
        Assert.Equal(1, node.ActiveVoiceCount);
    }

    static byte[] PartMode(bool gs, int channel, int mode)
    {
        if (!gs) return [0xf0, 0x43, 0x10, 0x4c, 8, (byte)channel, 7, (byte)mode, 0xf7];
        int block = channel == 9 ? 0 : channel < 9 ? channel + 1 : channel;
        int address = 0x10 + block;
        return [0xf0, 0x41, 0x10, 0x42, 0x12, 0x40, (byte)address, 0x15, (byte)mode,
            (byte)((-0x40 - address - 0x15 - mode) & 0x7f), 0xf7];
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void GSとXGの全16パートを正しいチャンネルとモードへ変換する(bool gs)
    {
        for (int ch = 0; ch < 16; ch++)
            for (int mode = 0; mode <= (gs ? 2 : 5); mode++)
            {
                var data = PartMode(gs, ch, mode);
                Assert.True(SoundFontNode.TryReadPartModeSysEx(data, out int channel, out bool percussion));
                Assert.Equal(ch, channel);
                Assert.Equal(mode != 0, percussion);
                data[2] = gs ? (byte)1 : (byte)0x1f;
                Assert.True(SoundFontNode.TryReadPartModeSysEx(data, out _, out _));
            }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void 不正なパート指定SysExを受け付けない(bool gs)
    {
        var valid = PartMode(gs, 10, 1);
        for (int length = 0; length < valid.Length; length++)
            Assert.False(SoundFontNode.TryReadPartModeSysEx(valid.AsSpan(0, length), out _, out _));
        foreach (int index in new[] { 0, 1, 2, 3, valid.Length - 1 })
        {
            var data = (byte[])valid.Clone(); data[index] = 0xff;
            Assert.False(SoundFontNode.TryReadPartModeSysEx(data, out _, out _));
        }
        Assert.False(SoundFontNode.TryReadPartModeSysEx(PartMode(gs, 10, gs ? 3 : 6), out _, out _));
        if (gs)
        {
            var badChecksum = PartMode(true, 10, 1); badChecksum[9] ^= 1;
            Assert.False(SoundFontNode.TryReadPartModeSysEx(badChecksum, out _, out _));
            var badAddress = PartMode(true, 10, 1); badAddress[6] = 0x20;
            badAddress[9] = (byte)((-0x40 - 0x20 - 0x15 - 1) & 0x7f);
            Assert.False(SoundFontNode.TryReadPartModeSysEx(badAddress, out _, out _));
        }
        else Assert.False(SoundFontNode.TryReadPartModeSysEx(PartMode(false, 16, 1), out _, out _));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void パート指定はドラムチャンネルと自動認識より優先し_同時に異なるキットを選べる(bool gs)
    {
        var path = Sf2(multipleDrumKits: true);
        float[] Render(int ch, int program, int mode, int bank = 0)
        {
            using var node = Node(path);
            var c = Context();
            c.MidiInputs[0].AddSysEx(0, PartMode(gs, ch, mode));
            c.MidiInputs[0].Add(new(0, (byte)(0xb0 + ch), 0, (byte)bank));
            c.MidiInputs[0].Add(new(0, (byte)(0xc0 + ch), (byte)program, 0));
            c.MidiInputs[0].Add(new(0, (byte)(0x90 + ch), 60, 100));
            node.Process(c);
            return (float[])c.AudioOutputs[0].Clone();
        }
        static double Power(float[] audio) => audio.Sum(x => (double)x * x);
        var kit0 = Render(9, 0, 1);
        var kit8 = Render(10, 8, gs ? 2 : 5);
        Assert.True(Power(kit8) > 0.00001);
        Assert.True(Power(kit8) < Power(kit0) * 0.5);
        // 明示 Normal で、既定ドラム ch10 と bank127 の両方を上書きする。
        var normal = Render(9, 1, 0, 127);
        Assert.True(Power(normal) > 0);
        Assert.True(Power(normal) < Power(kit0) * 0.1);

        using var mixed = Node(path, new() { ["gsXgDrums"] = false });
        var context = Context();
        context.MidiInputs[0].AddSysEx(0, PartMode(gs, 9, 1));
        context.MidiInputs[0].AddSysEx(0, PartMode(gs, 10, gs ? 2 : 5));
        context.MidiInputs[0].Add(new(0, 0xc9, 0, 0));
        context.MidiInputs[0].Add(new(0, 0xca, 8, 0));
        context.MidiInputs[0].Add(new(0, 0x99, 60, 100));
        context.MidiInputs[0].Add(new(0, 0x9a, 60, 100));
        mixed.Process(context);
        Assert.Equal(2, mixed.ActiveVoiceCount);
        for (int i = 0; i < Block; i++)
            Assert.InRange(Math.Abs(context.AudioOutputs[0][i] - kit0[i] - kit8[i]), 0, 0.00001);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void パート指定は受信位置から適用し_プログラムと設定を維持する(bool gs)
    {
        var path = Sf2(multipleDrumKits: true);
        var settings = new JsonObject { ["path"] = path, ["gsXgDrums"] = false };
        var saved = settings.DeepClone();
        using var node = Node(path, settings);
        var c = Context();
        c.MidiInputs[0].Add(new(0, 0xca, 8, 0));
        c.MidiInputs[0].Add(new(0, 0x9a, 60, 100)); // メロディには program8 がないため無音
        c.MidiInputs[0].AddSysEx(240, PartMode(gs, 10, 1));
        c.MidiInputs[0].Add(new(240, 0x9a, 60, 100));
        node.Process(c);
        Assert.All(c.AudioOutputs[0].Take(240), x => Assert.Equal(0, x));
        Assert.Contains(c.AudioOutputs[0].Skip(240), x => Math.Abs(x) > 0.001);
        Assert.True(JsonNode.DeepEquals(saved, settings));
    }

    [Fact]
    public void SFZではパート指定を無視し_発音を初期化しない()
    {
        using var node = Node(Sfz());
        var c = Context();
        Next(node, c, new MidiMessage(0, 0x90, 60, 100));
        c.MidiInputs[0].Clear();
        c.MidiInputs[0].AddSysEx(0, PartMode(true, 0, 1));
        c.MidiInputs[0].AddSysEx(240, PartMode(false, 0, 0));
        node.Process(c);
        Assert.Equal(1, node.ActiveVoiceCount);
        Assert.True(Energy(c) > 0.001);
    }

    [Theory]
    [InlineData("gm")]
    [InlineData("gm2")]
    [InlineData("gs")]
    [InlineData("mode1")]
    [InlineData("xg")]
    [InlineData("manual")]
    public void 初期化で全チャンネルの明示パート指定を解除する(string reset)
    {
        using var node = Node(Sf2(multipleDrumKits: true));
        var c = Context();
        c.MidiInputs[0].AddSysEx(0, PartMode(true, 9, 0)); // ch10 を Normal に
        c.MidiInputs[0].AddSysEx(0, PartMode(false, 10, 1)); // ch11 を Drum に
        node.Process(c);
        if (reset == "manual") node.Initialize(engineRunning: false);
        c.MidiInputs[0].Clear();
        if (reset != "manual")
        {
            int index = MidiResetNode.IndexOf(reset);
            c.MidiInputs[0].AddSysEx(0, MidiResetNode.Build(index, MidiResetNode.Kinds[index].DefaultDeviceId));
        }
        c.MidiInputs[0].Add(new(0, 0xca, 8, 0));
        c.MidiInputs[0].Add(new(0, 0x9a, 60, 100));
        node.Process(c);
        Assert.Equal(0, Energy(c)); // ch11 のドラム指定が消えた
        Next(node, c, new MidiMessage(0, 0xc9, 8, 0), new MidiMessage(0, 0x99, 60, 100));
        Assert.True(Energy(c) > 0.001); // ch10 は既定のドラムに戻った
    }

    [Theory]
    [InlineData("smpl", 0x80000000u)]
    [InlineData("smpl", 0xffffffffu)]
    [InlineData("sm24", 0x80000000u)]
    public void SF2のサイズ制限では専用メッセージを返し_巨大なデータを確保しない(string chunk, uint size)
    {
        var path = Sf2();
        var bytes = File.ReadAllBytes(path);
        int header = bytes.AsSpan().IndexOf("smpl"u8);
        Assert.True(header >= 0);
        Encoding.ASCII.GetBytes(chunk).CopyTo(bytes, header);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(header + 4), size);
        File.WriteAllBytes(path, bytes);
        using var node = new SoundFontNode(new() { ["path"] = path });
        Assert.True(node.SizeLimitExceeded);
        Assert.Equal(SoundFontNode.SizeLimitMessage, node.Error);
        var context = Context();
        node.Process(context);
        Assert.Equal(0, Energy(context));
    }

    [Fact]
    public void ゲインだけは音源を読み直さず反映する()
    {
        var path = Wave();
        using var a = Node(path);
        using var b = Node(path);
        Assert.True(b.TryApplySettings(new() { ["path"] = path, ["gainDb"] = -6.0 }));
        var ca = Context(); var cb = Context();
        Next(a, ca, new MidiMessage(0, 0x90, 60, 100));
        Next(b, cb, new MidiMessage(0, 0x90, 60, 100));
        Assert.InRange(Energy(cb) / Energy(ca), 0.25, 0.253);
        Assert.False(b.TryApplySettings(new() { ["path"] = path, ["maxVoices"] = 128 }));
    }

    [Theory]
    [InlineData("wav")]
    [InlineData("sfz")]
    [InlineData("sf2")]
    public void サンプルレート変更時に元ファイルを読み直さない(string format)
    {
        var path = format switch { "wav" => Wave(), "sfz" => Sfz(), _ => Sf2() };
        using var node = Node(path);
        File.Delete(path);
        if (format == "sfz") File.Delete(Path.Combine(_folder, "sample.wav"));
        node.Prepare(new(44100, Block));
        var c = Context(); c.SampleRate = 44100;
        Next(node, c, new MidiMessage(0, 0x90, 60, 100));
        Assert.True(Energy(c) > 0.001);
    }

    [Theory]
    [InlineData(SoundFileMajorFormat.Flac, SoundFileSubtype.Pcm16, "flac")]
    [InlineData(SoundFileMajorFormat.OggVorbis, SoundFileSubtype.Vorbis, "ogg")]
    [InlineData(SoundFileMajorFormat.Opus, SoundFileSubtype.Opus, "opus")]
    public void 配布するコーデックでSFZの圧縮サンプルを読める(SoundFileMajorFormat format, SoundFileSubtype subtype, string extension)
    {
        var wav = Wave();
        using (var reader = new WaveFileReader(wav))
        using (var writer = new SoundFileWriter(Path.Combine(_folder, "compressed." + extension), reader.WaveFormat,
            format, new SoundFileWriterOptions { Subtype = subtype }))
        {
            var samples = new float[Rate * 2];
            reader.ToSampleProvider().Read(samples);
            writer.WriteSamples(samples);
        }
        using var node = Node(Sfz($"<region> sample=compressed.{extension}"));
        Assert.Null(node.Warning);
        var c = Context();
        Next(node, c, new MidiMessage(0, 0x90, 60, 100));
        Assert.True(Energy(c) > 0.001);
    }

    [Fact]
    public void 初期音色とドラム設定を保存し_複製と履歴から復元できる()
    {
        using var session = new GraphSession();
        var path = Sf2();
        var model = session.AddNode(SoundFontNode.TypeId, 0, 0, new()
        {
            ["path"] = path, ["maxVoices"] = 32, ["percussionChannel"] = -1,
            ["channels"] = new JsonArray(new JsonObject { ["bank"] = 0, ["program"] = 0 }),
        });
        var before = session.CaptureNode(model.Id);
        var after = (JsonObject)model.Settings.DeepClone(); after["gainDb"] = -12;
        session.History.Execute(new NodeSettingsCommand(model.Id, model.Settings, after), session);
        session.History.Undo(session);
        Assert.True(JsonNode.DeepEquals(before.Settings, model.Settings));
        session.History.Redo(session);
        var document = ProjectDocument.FromJson(session.Save().ToJson());
        using var restored = new GraphSession();
        restored.Load(document);
        Assert.Equal(3, Assert.Single(restored.Graph.Nodes).Ports.Count);
        var copy = session.CaptureNode(model.Id); copy.Id = Guid.NewGuid();
        var duplicate = session.AddNode(copy);
        Assert.True(JsonNode.DeepEquals(model.Settings, duplicate.Settings));
        Assert.NotSame(session.GetNode(model.Id), session.GetNode(duplicate.Id));
    }

    [Fact]
    public void SF2のバンクとプログラム変更とドラムチャンネルを反映する()
    {
        var path = Sf2(multitimbral: true);
        double Render(byte channel, byte bank, byte program, JsonObject? settings = null)
        {
            using var node = Node(path, settings);
            var c = Context();
            Next(node, c, new MidiMessage(0, (byte)(0xb0 + channel), 0, bank),
                new MidiMessage(0, (byte)(0xc0 + channel), program, 0),
                new MidiMessage(0, (byte)(0x90 + channel), 60, 100));
            for (int i = 0; i < 5; i++) Next(node, c);
            return Energy(c);
        }
        var normal = Render(0, 0, 0);
        Assert.True(normal > 0.001);
        Assert.True(Render(0, 8, 0) < normal * 0.5);
        Assert.True(Render(0, 0, 1) < normal * 0.1);
        // ドラムは bank 128。メロディ用の bank 指定を受けてもドラムのまま。
        Assert.InRange(Render(9, 8, 1) / normal, 0.99, 1.01);
        Assert.True(Render(9, 0, 1, new() { ["percussionChannel"] = -1 }) < normal * 0.1);

        using var initial = Node(path, new()
        {
            ["channels"] = new JsonArray(new JsonObject { ["bank"] = 8, ["program"] = 0 }),
        });
        var context = Context();
        Next(initial, context, new MidiMessage(0, 0x90, 60, 100));
        for (int i = 0; i < 5; i++) Next(initial, context);
        Assert.InRange(Energy(context) / Render(0, 8, 0), 0.99, 1.01);
    }

    [Fact]
    public void 同時発音数を制限し_未対応メッセージで落ちない()
    {
        using var node = Node(Wave(), new() { ["maxVoices"] = 2 });
        var c = Context();
        c.MidiInputs[0].AddSysEx(0, [0xf0, 0x7e, 0x7f, 9, 1, 0xf7]);
        c.MidiInputs[0].Add(new(0, 0xf8, 0, 0));
        c.MidiInputs[0].Add(new(0, 0xa0, 60, 100));
        c.MidiInputs[0].Add(new(0, 0x90, 255, 255));
        c.MidiInputs[0].Add(new(-5, 0x90, 60, 100));
        c.MidiInputs[0].Add(new(100, 0x90, 64, 100));
        c.MidiInputs[0].Add(new(Block + 1, 0x90, 67, 100));
        node.Process(c);
        Assert.Equal(2, node.ActiveVoiceCount);
        Assert.True(Energy(c) > 0.001);
    }

    [Fact]
    public void 非同期の再選択と削除で古い結果を採用せず_接続を維持する()
    {
        var previous = SynchronizationContext.Current;
        var context = new PumpContext();
        SynchronizationContext.SetSynchronizationContext(context);
        try
        {
            using var session = new GraphSession { AsyncLoading = true };
            var path = Wave();
            var model = session.AddNode(SoundFontNode.TypeId, 0, 0, new() { ["path"] = path });
            var output = session.AddNode(GainNode.TypeId, 0, 0);
            Assert.Equal(ConnectionCheck.Ok, session.Connect(new(model.Id, "out1", output.Id, "in1")));
            var old = session.GetNode(model.Id);
            session.UpdateNodeSettings(model.Id, new() { ["path"] = Sfz() });
            Assert.IsType<PendingNode>(session.GetNode(model.Id));
            Assert.NotSame(old, session.GetNode(model.Id));
            var pending = session.GetNode(model.Id);
            var quieter = (JsonObject)model.Settings.DeepClone(); quieter["gainDb"] = -6;
            session.UpdateNodeSettings(model.Id, quieter);
            Assert.Same(pending, session.GetNode(model.Id)); // 音量操作のたびに読み込みを増やさない
            context.Pump(() => session.LoadingCount == 0);
            Assert.StartsWith("SFZ", Assert.IsType<SoundFontNode>(session.GetNode(model.Id)).FileInfo);
            Assert.Single(session.Graph.Connections);
            session.UpdateNodeSettings(model.Id, new() { ["path"] = path });
            session.RemoveNode(model.Id);
            context.Pump(() => session.LoadingCount == 0);
            Assert.Null(session.GetNode(model.Id));
        }
        finally { SynchronizationContext.SetSynchronizationContext(previous); }
    }

    // ---- 解放の確認: 捨てたノードの、サンプルの配列そのものが回収できること ----

    // テストのメソッドのローカル変数が配列を握らないよう、別のメソッドで取り出して、弱い参照だけを返す
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    static WeakReference[] SamplePools(GraphSession session, Guid id)
    {
        var node = Assert.IsType<SoundFontNode>(session.GetNode(id));
        const System.Reflection.BindingFlags Private = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
        var sampler = typeof(SoundFontNode).GetField("_sampler", Private)!.GetValue(node);
        Assert.NotNull(sampler);
        var pool = sampler.GetType().GetField("samplePool", Private)!.GetValue(sampler);
        var font = (NAudio.SoundFont.SoundFont)sampler.GetType().GetField("soundFont", Private)!.GetValue(sampler)!;
        Assert.NotNull(pool);
        return [new WeakReference(pool), new WeakReference(font.SampleData), new WeakReference(sampler)];
    }

    // Sf2() は毎回同じ名前のファイルに書く。パスが同じだと、ノードは作り直されない (TryApplySettings が true) ので、別の名前へコピーする
    string OtherSf2()
    {
        var other = Path.Combine(_folder, "other.sf2");
        File.Copy(Sf2(multitimbral: true), other, overwrite: true);
        return other;
    }

    static void CollectAll()
    {
        for (int i = 0; i < 3; i++)
        {
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: true);
            GC.WaitForPendingFinalizers();
        }
    }

    static void AssertReclaimed(WeakReference[] references, string what)
    {
        CollectAll();
        Assert.True(references.All(r => !r.IsAlive), $"{what}のあとも、サンプルの配列かサンプラーが生きている: " +
            string.Join(", ", references.Select((r, i) => $"{new[] { "float[]", "byte[]", "sampler" }[i]}={r.IsAlive}")));
    }

    [Fact]
    public void 削除したノードのサンプルの配列を残さない_同期()
    {
        using var session = new GraphSession();
        var model = session.AddNode(SoundFontNode.TypeId, 0, 0, new() { ["path"] = Sf2() });
        var references = SamplePools(session, model.Id);
        session.RemoveNode(model.Id);
        AssertReclaimed(references, "削除");
    }

    [Fact]
    public void 新規作成のあとサンプルの配列を残さない_同期()
    {
        using var session = new GraphSession();
        var model = session.AddNode(SoundFontNode.TypeId, 0, 0, new() { ["path"] = Sf2() });
        var references = SamplePools(session, model.Id);
        session.New();
        AssertReclaimed(references, "新規作成");
    }

    [Fact]
    public void ファイルを選び直したあと前のサンプルの配列を残さない_同期()
    {
        using var session = new GraphSession();
        var model = session.AddNode(SoundFontNode.TypeId, 0, 0, new() { ["path"] = Sf2() });
        var references = SamplePools(session, model.Id);
        session.UpdateNodeSettings(model.Id, new() { ["path"] = OtherSf2() });
        AssertReclaimed(references, "選び直し");
    }

    [Fact]
    public void エンジン動作中に削除したノードのサンプルの配列を残さない_同期()
    {
        using var session = new GraphSession();
        var model = session.AddNode(SoundFontNode.TypeId, 0, 0, new() { ["path"] = Sf2() });
        var references = SamplePools(session, model.Id);
        // 実機を使わずに「動作中」の状態にする: 破棄は、ブロックが 2 回以上進んでから (AudioEngine.CollectRetired)
        session.Engine.IsRunning = true;
        session.RemoveNode(model.Id);
        for (int i = 0; i < 3; i++) session.Engine.ProcessBlock(Block, Rate);
        session.Tick();
        session.Engine.IsRunning = false;
        AssertReclaimed(references, "動作中の削除");
    }

    [Fact]
    public void 非同期で読み込んだノードを削除したあとサンプルの配列を残さない()
    {
        var previous = SynchronizationContext.Current;
        var context = new PumpContext();
        SynchronizationContext.SetSynchronizationContext(context);
        try
        {
            using var session = new GraphSession { AsyncLoading = true };
            var model = session.AddNode(SoundFontNode.TypeId, 0, 0, new() { ["path"] = Sf2() });
            context.Pump(() => session.LoadingCount == 0);
            var references = SamplePools(session, model.Id);
            session.RemoveNode(model.Id);
            AssertReclaimed(references, "非同期で読み込んだあとの削除");
        }
        finally { SynchronizationContext.SetSynchronizationContext(previous); }
    }

    [Fact]
    public void 非同期でファイルを選び直したあと前のサンプルの配列を残さない()
    {
        var previous = SynchronizationContext.Current;
        var context = new PumpContext();
        SynchronizationContext.SetSynchronizationContext(context);
        try
        {
            using var session = new GraphSession { AsyncLoading = true };
            var model = session.AddNode(SoundFontNode.TypeId, 0, 0, new() { ["path"] = Sf2() });
            context.Pump(() => session.LoadingCount == 0);
            var references = SamplePools(session, model.Id);
            session.UpdateNodeSettings(model.Id, new() { ["path"] = OtherSf2() });
            context.Pump(() => session.LoadingCount == 0);
            Assert.IsType<SoundFontNode>(session.GetNode(model.Id));
            AssertReclaimed(references, "非同期の選び直し");
        }
        finally { SynchronizationContext.SetSynchronizationContext(previous); }
    }

    [Fact]
    public void 非同期で新規作成したあとサンプルの配列を残さない()
    {
        var previous = SynchronizationContext.Current;
        var context = new PumpContext();
        SynchronizationContext.SetSynchronizationContext(context);
        try
        {
            using var session = new GraphSession { AsyncLoading = true };
            var model = session.AddNode(SoundFontNode.TypeId, 0, 0, new() { ["path"] = Sf2() });
            context.Pump(() => session.LoadingCount == 0);
            var references = SamplePools(session, model.Id);
            session.New();
            AssertReclaimed(references, "非同期で読み込んだあとの新規作成");
        }
        finally { SynchronizationContext.SetSynchronizationContext(previous); }
    }

    [Fact]
    public void 失敗したファイルを修正して同じ設定で再読み込みできる()
    {
        using var session = new GraphSession();
        var path = Path.Combine(_folder, "test.sfz");
        var model = session.AddNode(SoundFontNode.TypeId, 0, 0, new() { ["path"] = path });
        Assert.NotNull(Assert.IsType<SoundFontNode>(session.GetNode(model.Id)).Error);
        Sfz();
        session.UpdateNodeSettings(model.Id, model.Settings, forceReload: true);
        Assert.Null(Assert.IsType<SoundFontNode>(session.GetNode(model.Id)).Error);
    }

    [Theory]
    [InlineData(64)]
    [InlineData(256)]
    public void 多声音源の処理時間とメモリを計測する(int voices)
    {
        var path = Sfz("<region> sample=sample.wav loop_mode=loop_continuous");
        var before = GC.GetAllocatedBytesForCurrentThread();
        using var node = Node(path, new() { ["maxVoices"] = voices });
        var loadingBytes = GC.GetAllocatedBytesForCurrentThread() - before;
        var c = Context();
        for (int i = 0; i < voices; i++) c.MidiInputs[0].Add(new(0, (byte)(0x90 + i / 32), (byte)(48 + i % 32), 100));
        node.Process(c);
        for (int i = 0; i < 20; i++) Next(node, c);
        Assert.Equal(voices, node.ActiveVoiceCount);
        var watch = Stopwatch.StartNew();
        before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 200; i++) Next(node, c);
        var renderingBytes = GC.GetAllocatedBytesForCurrentThread() - before;
        watch.Stop();
        Assert.True(Energy(c) > 0);
        Assert.All(c.AudioOutputs.SelectMany(x => x), x => Assert.True(float.IsFinite(x)));
        TestContext.Current.TestOutputHelper?.WriteLine($"{voices} voices / 2 seconds: {watch.Elapsed.TotalMilliseconds:F1} ms; load {loadingBytes} bytes; render {renderingBytes} bytes");
    }

    [Fact]
    public void 定常処理のイベント変換ではメモリを確保しない()
    {
        using var node = Node(Wave());
        var c = Context();
        MidiMessage[] messages = [new MidiMessage(0, 0xb0, 7, 100), new MidiMessage(0, 0xc0, 0, 0), new MidiMessage(0, 0xd0, 30, 0),
            new MidiMessage(0, 0xe0, 0, 64), new MidiMessage(0, 0x90, 60, 100), new MidiMessage(400, 0x80, 60, 0)];
        for (int i = 0; i < 200; i++) Next(node, c, messages);
        // JIT と共有キャッシュの初期化が重なる場合は、安定した区間で測る。
        long allocated = long.MaxValue;
        var watch = Stopwatch.StartNew();
        for (int attempt = 0; attempt < 5 && allocated != 0; attempt++)
        {
            var start = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 100; i++) Next(node, c, messages);
            allocated = Math.Min(allocated, GC.GetAllocatedBytesForCurrentThread() - start);
        }
        Assert.True(allocated == 0, $"100 ブロック: {allocated} bytes / {watch.ElapsedMilliseconds} ms");
    }

    sealed class PumpContext : SynchronizationContext
    {
        readonly BlockingCollection<(SendOrPostCallback Callback, object? State)> _queue = [];
        public override void Post(SendOrPostCallback d, object? state) => _queue.Add((d, state));
        public void Pump(Func<bool> done)
        {
            var timeout = Environment.TickCount64 + 10000;
            while (!done() && Environment.TickCount64 < timeout)
                if (_queue.TryTake(out var item, 50)) item.Callback(item.State);
            Assert.True(done());
        }
    }

    // 小さな自作 SF2。テストを外部の音源ファイルに依存させない。
    string Sf2(bool multitimbral = false, bool multipleDrumKits = false)
    {
        static byte[] Data(Action<BinaryWriter> write)
        {
            using var stream = new MemoryStream(); using var writer = new BinaryWriter(stream);
            write(writer); return stream.ToArray();
        }
        static void Name(BinaryWriter w, string name) { var bytes = new byte[20]; Encoding.ASCII.GetBytes(name).CopyTo(bytes, 0); w.Write(bytes); }
        static byte[] Join(params byte[][] chunks) => chunks.SelectMany(x => x).ToArray();
        static byte[] Chunk(string id, byte[] bytes) => Data(w => { w.Write(Encoding.ASCII.GetBytes(id)); w.Write(bytes.Length); w.Write(bytes); if (bytes.Length % 2 != 0) w.Write((byte)0); });
        static byte[] List(string type, params byte[][] chunks) => Chunk("LIST", Join(Encoding.ASCII.GetBytes(type), Join(chunks)));
        (ushort Bank, ushort Program, ushort Attenuation)[] presets = multipleDrumKits
            ? [(0, 0, 0), (0, 1, 400), (128, 0, 0), (128, 8, 200)]
            : multitimbral ? [(0, 0, 0), (8, 0, 200), (0, 1, 400), (128, 0, 0)] : [(0, 0, 0)];
        var phdr = Chunk("phdr", Data(w =>
        {
            for (int i = 0; i <= presets.Length; i++)
            {
                var preset = i < presets.Length ? presets[i] : default;
                Name(w, i < presets.Length ? $"Preset{i}" : "EOP");
                w.Write(preset.Program); w.Write(preset.Bank); w.Write((ushort)i); w.Write(new byte[12]);
            }
        }));
        var pbag = Chunk("pbag", Data(w => { for (int i = 0; i <= presets.Length; i++) { w.Write((ushort)(i * 2)); w.Write((ushort)0); } }));
        var pgen = Chunk("pgen", Data(w => { foreach (var p in presets) { w.Write((ushort)48); w.Write(p.Attenuation); w.Write((ushort)41); w.Write((ushort)0); } }));
        var inst = Chunk("inst", Data(w => { Name(w, "Instrument"); w.Write((ushort)0); Name(w, "EOI"); w.Write((ushort)1); }));
        var shdr = Chunk("shdr", Data(w => { Name(w, "Sample"); w.Write(0); w.Write(1024); w.Write(0); w.Write(1024); w.Write(Rate); w.Write((byte)60); w.Write((byte)0); w.Write((ushort)0); w.Write((ushort)1); w.Write(new byte[46]); }));
        var igen = Chunk("igen", Data(w => { w.Write((ushort)54); w.Write((ushort)1); w.Write((ushort)58); w.Write((ushort)60); w.Write((ushort)53); w.Write((ushort)0); }));
        var pdta = List("pdta", phdr, pbag, Chunk("pmod", new byte[10]),
            pgen, inst, Chunk("ibag", [0, 0, 0, 0, 3, 0, 0, 0]), Chunk("imod", new byte[10]), igen, shdr);
        var samples = Data(w => { for (int i = 0; i < 1024; i++) w.Write((short)(10000 * Math.Sin(2 * Math.PI * i / 64))); w.Write(new byte[92]); });
        var bytes = Chunk("RIFF", Join(Encoding.ASCII.GetBytes("sfbk"), List("INFO", Chunk("ifil", [2, 0, 4, 0]), Chunk("INAM", Encoding.ASCII.GetBytes("Test\0\0"))), List("sdta", Chunk("smpl", samples)), pdta));
        var path = Path.Combine(_folder, "test.sf2"); File.WriteAllBytes(path, bytes); return path;
    }
}
