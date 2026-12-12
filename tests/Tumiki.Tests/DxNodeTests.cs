// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Text.Json.Nodes;
using Tumiki.Audio.Engine;
using Tumiki.Audio.Nodes;
using Tumiki.Core.Graph;
using Tumiki.Core.Plugins;
using Tumiki.Plugins;
using Tumiki.Plugins.Scanning;

namespace Tumiki.Tests;

/// <summary>
/// 実際の DirectX プラグインを使うテスト。入っていない環境では飛ばす。
/// 64bit の DX: Cakewalk の Para-Q と Tempo Delay (Shared Plugins)。64bit の DXi: Cakewalk の Groove Player。
/// 32bit の DXi: Synth1 DXi と EDIROL Hyper Canvas DXi (ブリッジで動かす)。
/// </summary>
[Collection("Plugins")]
public class DxNodeTests
{
    // DX の置き場所は、登録 (InprocServer32) に書かれた DLL と同じにする (スキャンの結果と比べるため)
    static string ParaQPath => TestPlugins.Path("ParaQ.Dx");
    const string ParaQId = "{F98732D7-078D-4629-B7F6-323550C41D48}";
    static string TempoDelayPath => TestPlugins.Path("TempoDelay.Dx");
    const string TempoDelayId = "{5F55B920-EC21-4A72-8D43-C839DE4A8544}";
    static string GroovePath => TestPlugins.Path("GroovePlayer.Dxi");
    const string GrooveId = "{F718845E-BC87-4248-83C4-A9C99294EA63}";
    static string Synth1Path => TestPlugins.Path("Synth1.Dxi.32");
    const string Synth1Id = "{6F201F02-C807-11D5-9B2A-080031011C2B}";
    static string HyperCanvasPath => TestPlugins.Path("HyperCanvas.Dxi.32");
    const string HyperCanvasId = "{16E2E39D-BF3F-406C-8029-070E92F2260E}";

    static JsonObject Settings(string path, string id, string name, bool instrument, int bitness = 64) =>
        PluginNodes.CreateSettings(new PluginInfo(path, id, name, "", instrument ? "DXi" : "DX",
            instrument ? PluginKind.Instrument : PluginKind.Effect, bitness, "DX"));

    sealed class Rig : IDisposable
    {
        public const int Block = 512;

        public IPluginNode Node { get; }

        public ProcessContext Context { get; }

        double _phase;

        public Rig(JsonObject settings)
        {
            NodeFactoryContext.SampleRate = 48000;
            Node = (IPluginNode)PluginNodes.Create("DX", settings);
            Assert.True(Node.IsLoaded, Node.Error);
            Node.Prepare(new EngineFormat(48000, Block));
            int Count(PortKind kind, PortDirection direction) => Node.Ports.Count(p => p.Kind == kind && p.Direction == direction);
            Context = new ProcessContext(Count(PortKind.Audio, PortDirection.Input), Count(PortKind.Audio, PortDirection.Output),
                Count(PortKind.Midi, PortDirection.Input), Count(PortKind.Midi, PortDirection.Output), Block) { Frames = Block, SampleRate = 48000 };
        }

        public void Dispose() => Node.Dispose();

        /// <summary>最初のブロックの offset の位置に SysEx を置いて、blocks ブロック処理する (messages は先頭)。RMS は <see cref="Run"/> と同じ。</summary>
        public double RunSysEx(int blocks, byte[] sysex, int offset, params MidiMessage[] messages)
        {
            Context.MidiInputs[0].AddSysEx(offset, sysex);
            return Run(blocks, messages);
        }

        /// <summary>blocks ブロック処理して、最初の出力の RMS を返す。入力には 440 Hz・振幅 0.25 の正弦波を入れる。最初のブロックの先頭で messages を送る。</summary>
        public double Run(int blocks, params MidiMessage[] messages)
        {
            foreach (var m in messages) Context.MidiInputs[0].Add(m);
            double sum = 0;
            long count = 0;
            for (var b = 0; b < blocks; b++)
            {
                for (var i = 0; i < Block; i++)
                {
                    var v = (float)(0.25 * Math.Sin(_phase));
                    _phase += 2 * Math.PI * 440 / 48000;
                    foreach (var input in Context.AudioInputs) input[i] = v;
                }
                Node.Process(Context);
                foreach (var midi in Context.MidiInputs) midi.Clear();
                foreach (var v in Context.AudioOutputs[0].AsSpan(0, Block))
                {
                    sum += v * (double)v;
                    count++;
                }
            }
            return Math.Sqrt(sum / count);
        }
    }

    const double InputRms = 0.25 / 1.41421356;

    [Fact]
    public void DXのエフェクトは音を通し_パラメータで音が変わる()
    {
        Assert.SkipUnless(File.Exists(ParaQPath), "Cakewalk Para-Q がありません");
        using var rig = new Rig(Settings(ParaQPath, ParaQId, "Cakewalk Para-Q", false));
        var node = rig.Node;
        Assert.IsType<DxNode>(node);
        Assert.Equal("DX", node.Format);
        Assert.False(node.IsInstrument);
        Assert.True(node.SupportsBypass);
        Assert.Equal(["in1", "in2"], node.Ports.Where(p => p.Kind == PortKind.Audio && p.Direction == PortDirection.Input).Select(p => p.Id));
        Assert.Equal(["out1", "out2"], node.Ports.Where(p => p.Kind == PortKind.Audio && p.Direction == PortDirection.Output).Select(p => p.Id));
        Assert.Contains(node.Ports, p => p.Kind == PortKind.Midi && p.Id == "midi");
        Assert.True(node.HasEditor);

        // 既定 (中立) の設定では、入力と同じ大きさで通る
        Assert.Equal(InputRms, rig.Run(20), 2);

        // 出力のレベル (Level) を 0 にすると、音が小さくなる (Para-Q の Level は 0 で約 -20 dB。無音にはならない)
        var level = node.GetParameterValues().Single(p => p.Name == "Level");
        Assert.Equal(1.0, level.Value, 3);
        node.SetParameterValue(level.Key, 0.0);
        Assert.Equal(0.0, node.GetParameterValues().Single(p => p.Name == "Level").Value, 3);
        Assert.True(rig.Run(20) < InputRms * 0.3, "Level を 0 にしても音が小さくならない");

        // 真偽のパラメータ (Power) は 2 段
        Assert.Equal(2, node.GetParameterValues().Single(p => p.Name == "Power").Steps);
    }

    [Fact]
    public void 状態を保存して復元できる_プリセットのファイルも()
    {
        Assert.SkipUnless(File.Exists(ParaQPath), "Cakewalk Para-Q がありません");
        var settings = Settings(ParaQPath, ParaQId, "Cakewalk Para-Q", false);
        var dir = Path.Combine(AppContext.BaseDirectory, "DxNodeTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string key;
            var saved = new JsonObject();
            var preset = Path.Combine(dir, "test" + DxNode.PresetFileExtension);
            using (var rig = new Rig((JsonObject)settings.DeepClone()))
            {
                key = rig.Node.GetParameterValues().Single(p => p.Name == "Gain 1").Key;
                rig.Node.SetParameterValue(key, 0.8);
                ((IStatefulNode)rig.Node).CaptureState(saved);
                rig.Node.SavePreset(preset);
            }
            Assert.False(string.IsNullOrEmpty(saved["state"]?.GetValue<string>()));

            using (var rig = new Rig(saved))
            {
                Assert.Null(rig.Node.StateWarning);
                Assert.Equal(0.8, rig.Node.GetParameterValues().Single(p => p.Key == key).Value, 3);
            }

            using (var rig = new Rig((JsonObject)settings.DeepClone()))
            {
                Assert.Equal(0.5, rig.Node.GetParameterValues().Single(p => p.Key == key).Value, 3);
                rig.Node.LoadPreset(preset);
                Assert.Equal(0.8, rig.Node.GetParameterValues().Single(p => p.Key == key).Value, 3);
            }

            // 別のプラグインのプリセットは断る
            Assert.SkipUnless(File.Exists(TempoDelayPath), "Cakewalk Tempo Delay がありません");
            using (var rig = new Rig(Settings(TempoDelayPath, TempoDelayId, "Cakewalk Tempo Delay", false)))
                Assert.Throws<InvalidDataException>(() => rig.Node.LoadPreset(preset));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void エンジンを止めて動かし直しても_音が通る()
    {
        Assert.SkipUnless(File.Exists(ParaQPath), "Cakewalk Para-Q がありません");
        using var rig = new Rig(Settings(ParaQPath, ParaQId, "Cakewalk Para-Q", false));
        Assert.Equal(InputRms, rig.Run(10), 2);
        ((IEngineStopAwareNode)rig.Node).OnEngineStopped();
        rig.Node.Prepare(new EngineFormat(48000, Rig.Block));
        Assert.Equal(InputRms, rig.Run(10), 2);

        // サンプルレートが変わったら、つなぎ直して動く
        rig.Node.Prepare(new EngineFormat(44100, Rig.Block));
        rig.Context.SampleRate = 44100;
        Assert.Equal(InputRms, rig.Run(10), 2);
    }

    [Fact]
    public void MFXを持つエフェクトも_エフェクトとして音を通す()
    {
        // Tempo Delay は、テンポを知るために IMfxSoftSynth を持つが、登録はエフェクト (CakewalkPlugIns)
        Assert.SkipUnless(File.Exists(TempoDelayPath), "Cakewalk Tempo Delay がありません");
        using var rig = new Rig(Settings(TempoDelayPath, TempoDelayId, "Cakewalk Tempo Delay", false));
        Assert.False(rig.Node.IsInstrument);
        Assert.True(rig.Node.Ports.Count(p => p.Kind == PortKind.Audio && p.Direction == PortDirection.Input) == 2);
        Assert.True(rig.Run(40) > 0.01, "Tempo Delay が音を通さない");
    }

    [Fact]
    public void DXiは音の入力を出さず_処理が回る()
    {
        // Groove Player はループの素材がないと鳴らないので、作れて MFX につながり、処理が回ることまでを見る
        Assert.SkipUnless(File.Exists(GroovePath), "Cakewalk Groove Player がありません");
        using var rig = new Rig(Settings(GroovePath, GrooveId, "Groove", true));
        var node = rig.Node;
        Assert.True(node.IsInstrument);
        Assert.False(node.SupportsBypass);
        Assert.DoesNotContain(node.Ports, p => p.Kind == PortKind.Audio && p.Direction == PortDirection.Input);
        Assert.Equal(["out1", "out2"], node.Ports.Where(p => p.Kind == PortKind.Audio && p.Direction == PortDirection.Output).Select(p => p.Id));
        rig.Run(20, new MidiMessage(0, 0x90, 60, 100));
        ((IPanicAwareNode)node).Panic();
        rig.Run(5);
        Assert.NotNull(node.SaveState());
    }

    [Fact]
    public void DXiの32bit版はブリッジで動き_MIDIで鳴り_止めると声が消える()
    {
        Assert.SkipUnless(File.Exists(Synth1Path), "Synth1 DXi がありません");
        var settings = Settings(Synth1Path, Synth1Id, "Synth1 DXi", true, bitness: 32);
        Assert.True(BridgedPluginNode.NeedsBridge(settings));
        using var rig = new Rig(settings);
        var node = rig.Node;
        Assert.IsType<BridgedPluginNode>(node);
        Assert.Equal("DX", node.Format);
        Assert.True(node.IsInstrument);
        Assert.DoesNotContain(node.Ports, p => p.Kind == PortKind.Audio && p.Direction == PortDirection.Input);

        Assert.True(rig.Run(5) < 1e-4, "鳴らす前から音が出ている");
        var sounding = rig.Run(40, new MidiMessage(100, 0x90, 60, 100));
        Assert.True(sounding > 0.01, $"ノートオンで鳴らない (RMS {sounding})");

        // 鳴らしたまま止めて、動かし直すと、前の声はリリースで消えていき (約 1 秒)、鳴り続けない (ほかの形式と同じ仕様)
        ((IEngineStopAwareNode)node).OnEngineStopped();
        node.Prepare(new EngineFormat(48000, Rig.Block));
        rig.Run(250);
        Assert.True(rig.Run(40) < 1e-3, "止めたあとも鳴り続ける");

        Assert.NotNull(node.SaveState());
    }

    [Fact]
    public void エディタを閉じてもブリッジが落ちず_開き直せる()
    {
        // Hyper Canvas DXi は、プロパティページを捨てるときの SetObjects(0, NULL) で落ちていた (エディタを閉じる・表示スケールを変えるとき)
        Assert.SkipUnless(File.Exists(HyperCanvasPath), "Hyper Canvas DXi がありません");
        using var rig = new Rig(Settings(HyperCanvasPath, HyperCanvasId, "EDIROL Hyper Canvas", true, bitness: 32));
        var node = (BridgedPluginNode)rig.Node;
        using var closed = new ManualResetEventSlim();
        node.EditorWindowClosed += (_, _) => closed.Set();
        for (var round = 0; round < 2; round++)
        {
            closed.Reset();
            Assert.Null(node.OpenEditorWindow(0));
            Assert.True(node.IsEditorWindowOpen);
            node.CloseEditorWindow();
            Assert.True(closed.Wait(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken), "閉じた通知が来ません");
        }

        // ブリッジが生きていれば、ノートオンで鳴る (落ちていれば無音)
        var sounding = rig.Run(40, new MidiMessage(100, 0x90, 60, 100));
        Assert.True(sounding > 0.001, $"エディタを閉じたあと、ノートオンで鳴らない (RMS {sounding})");
    }

    [Fact]
    public void DXiにSysExが届き_音源の状態が変わる()
    {
        // Hyper Canvas DXi (GM2 の音源) は、ユニバーサルのマスターボリュームの SysEx に従う。32bit なので、ブリッジの共有メモリの SysEx の領域も通る。
        // MFX では、SysEx は OnInput (3 バイトまで) では渡せず、OnEvents で渡す
        Assert.SkipUnless(File.Exists(HyperCanvasPath), "Hyper Canvas DXi がありません");
        byte[] volume0 = [0xF0, 0x7F, 0x7F, 0x04, 0x01, 0x00, 0x00, 0xF7];
        byte[] volumeMax = [0xF0, 0x7F, 0x7F, 0x04, 0x01, 0x7F, 0x7F, 0xF7];
        using var rig = new Rig(Settings(HyperCanvasPath, HyperCanvasId, "EDIROL Hyper Canvas", true, bitness: 32));
        Assert.IsType<BridgedPluginNode>(rig.Node);

        // オルガン (プログラム 16) のノートを鳴らし続ける
        var loud = rig.Run(40, new MidiMessage(0, 0xC0, 16, 0), new MidiMessage(100, 0x90, 60, 100));
        Assert.True(loud > 0.005, $"ノートオンで鳴らない (RMS {loud})");

        // 音量 0 の SysEx (ブロックの途中の位置に置く)。次のブロックから無音になる
        rig.RunSysEx(1, volume0, 37);
        var muted = rig.Run(20);
        Assert.True(muted < loud * 0.01, $"SysEx (音量 0) が効かない (RMS {muted}、前は {loud})");

        // 最大に戻して、ノートを鳴らし直すと、また鳴る
        rig.RunSysEx(1, volumeMax, 0, new MidiMessage(0, 0x90, 64, 100));
        var restored = rig.Run(20);
        Assert.True(restored > loud * 0.1, $"SysEx (音量 最大) で戻らない (RMS {restored}、最初は {loud})");
    }

    [Fact]
    public void スキャンで登録からDXとDXiが見つかる()
    {
        // ある分だけ確かめる (どれか 1 つでもあれば動かす)
        var paraQPath = TestPlugins.Find("ParaQ.Dx");
        var synth1Path = TestPlugins.Find("Synth1.Dxi.32");
        Assert.SkipUnless(paraQPath != null || synth1Path != null, "DirectX プラグインがありません");
        var (plugins, _) = PluginScanService.EnumerateDxPlugins();
        Assert.All(plugins, p => Assert.Equal("DX", p.Format));
        if (paraQPath != null)
        {
            var paraq = plugins.Single(p => p.ClassId == ParaQId);
            Assert.Equal(PluginKind.Effect, paraq.Kind);
            Assert.Equal(64, paraq.Bitness);
            Assert.Equal(paraQPath, paraq.Path, ignoreCase: true);
            Assert.Equal(DxNode.TypeId, PluginNodes.TypeIdFor(paraq));
        }
        if (TestPlugins.Find("TempoDelay.Dx") != null) Assert.Equal(PluginKind.Effect, plugins.Single(p => p.ClassId == TempoDelayId).Kind);
        if (synth1Path != null)
        {
            var synth1 = plugins.Single(p => p.ClassId == Synth1Id);
            Assert.Equal(PluginKind.Instrument, synth1.Kind);
            Assert.Equal(32, synth1.Bitness);
            Assert.Equal("Synth1 DXi", synth1.Name);
        }
    }
}
