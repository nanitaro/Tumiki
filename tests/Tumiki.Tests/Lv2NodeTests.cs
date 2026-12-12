// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Text.Json.Nodes;
using Tumiki.Audio.Engine;
using Tumiki.Audio.Nodes;
using Tumiki.Core.Graph;
using Tumiki.Core.Plugins;
using Tumiki.Plugins;
using Tumiki.Plugins.Control;
using Tumiki.Plugins.Scanning;

namespace Tumiki.Tests;

/// <summary>
/// 実際の LV2 プラグインを使うテスト。入っていない環境では飛ばす。
/// エフェクトは dpl (リミッター)、MIDI エフェクトは midifilter (どちらも x42。64bit と 32bit)、音源は ADLplug と OPNplug (64bit、JUCE 製)。
/// 同じ検査を、本体の中・x64 のブリッジ・x86 のブリッジで行う。
/// </summary>
[Collection("Plugins")]
public partial class Lv2NodeTests
{
    // tests/test-plugins.jsonc のキー。32bit 版は、キーの後ろに ".32" を付けたもの (Settings(Where, ...) が付ける)
    const string Dpl = "Dpl.Lv2";
    const string Filter = "MidiFilter.Lv2";
    const string Adl = "ADLplug.Lv2";
    const string Opn = "OPNplug.Lv2";
    const string DplUri = "http://gareus.org/oss/lv2/dpl#stereo";
    const string FilterUri = "http://gareus.org/oss/lv2/midifilter#";

    public enum Where
    {
        InProcess,
        Bridge64,
        Bridge32,
    }

    /// <summary>plugin は tests/test-plugins.jsonc のキー。バンドルが無ければ飛ばす。</summary>
    static JsonObject Settings(string plugin, string uri, PluginKind kind, bool bridge = false)
    {
        var path = TestPlugins.Path(plugin);
        var settings = PluginNodes.CreateSettings(new PluginInfo(path, uri, "lv2", "", "", kind, 64, "LV2"));
        if (bridge) settings["bridge"] = true;
        return settings;
    }

    static JsonObject Settings(Where where, string plugin, string uri, PluginKind kind) =>
        Settings(where == Where.Bridge32 ? plugin + ".32" : plugin, uri, kind, where == Where.Bridge64);

    sealed class Rig : IDisposable
    {
        public const int Block = 512;

        public IAudioNode Node { get; }

        public IPluginNode Plugin => (IPluginNode)Node;

        public ProcessContext Context { get; }

        public List<MidiMessage> MidiOut { get; } = [];

        public Rig(JsonObject settings, Type expected)
        {
            NodeFactoryContext.SampleRate = 48000;
            Node = PluginNodes.Create("LV2", settings);
            Assert.Null(Plugin.Error);
            Assert.IsType(expected, Node);
            Node.Prepare(new EngineFormat(48000, Block));
            int Count(PortKind kind, PortDirection direction) => Node.Ports.Count(p => p.Kind == kind && p.Direction == direction);
            Context = new ProcessContext(Count(PortKind.Audio, PortDirection.Input), Count(PortKind.Audio, PortDirection.Output),
                Count(PortKind.Midi, PortDirection.Input), Count(PortKind.Midi, PortDirection.Output), Block) { Frames = Block, SampleRate = 48000 };
        }

        public Rig(Where where, string bundle, string uri, PluginKind kind)
            : this(Settings(where, bundle, uri, kind), where == Where.InProcess ? typeof(Lv2Node) : typeof(BridgedPluginNode))
        {
        }

        public void Dispose() => Node.Dispose();

        /// <summary>blocks ブロック処理して、最後のブロックのピークを返す。最初のブロックで messages を送る。</summary>
        public float Run(int blocks, params MidiMessage[] messages)
        {
            foreach (var m in messages) Context.MidiInputs[0].Add(m);
            float peak = 0;
            for (int b = 0; b < blocks; b++)
            {
                foreach (var o in Context.MidiOutputs) o.Clear();
                Node.Process(Context);
                Context.MidiInputs[0].Clear();
                foreach (var o in Context.MidiOutputs) MidiOut.AddRange(o.Messages);
                peak = 0;
                foreach (var output in Context.AudioOutputs)
                    foreach (var v in output.AsSpan(0, Block)) peak = Math.Max(peak, Math.Abs(v));
            }
            return peak;
        }

        public double Value(string key) => Plugin.GetParameterValues().Single(p => p.Key == key).Value;

        public void WaitPrograms(int count) =>
            Assert.True(SpinWait.SpinUntil(() => Plugin.ProgramCount(0) >= count, 10_000), $"プリセットが {Plugin.ProgramCount(0)} 個しかない");
    }

    [Theory]
    [InlineData(Where.InProcess)]
    [InlineData(Where.Bridge64)]
    [InlineData(Where.Bridge32)]
    public void エフェクトは音を通し_リミッターが効き_遅延を知らせ_状態が戻る(Where where)
    {
        JsonObject saved;
        using (var rig = new Rig(where, Dpl, DplUri, PluginKind.Effect))
        {
            Assert.Equal(["midi", "in1", "in2", "out1", "out2"], rig.Node.Ports.Select(p => p.Id));
            Assert.True(rig.Plugin.HasEditor);
            Assert.True(((ILatencyNode)rig.Node).LatencySamples > 0, "遅延が報告されない");

            var phase = 0.0;
            void Feed(float level)
            {
                foreach (var input in rig.Context.AudioInputs)
                    for (int i = 0; i < Rig.Block; i++) input[i] = level * (float)Math.Sin((phase + i) * 2 * Math.PI * 1000 / 48000);
                phase += Rig.Block;
            }
            float Level(float level)
            {
                float peak = 0;
                for (int i = 0; i < 100; i++)
                {
                    Feed(level);
                    peak = rig.Run(1);
                }
                return peak;
            }
            // 小さい音はそのまま、しきい値 (-1 dB = 0.891) を超える音は抑えられる
            Assert.InRange(Level(0.1f), 0.095f, 0.105f);
            Assert.InRange(Level(2f), 0.7f, 0.95f);

            rig.Plugin.SetParameterValue("threshold", 0);
            rig.Run(1);
            Assert.InRange(Level(2f), 0.2f, 0.35f); // -10 dB = 0.316
            Assert.Equal(0, rig.Value("threshold"), 3);

            saved = new JsonObject();
            ((IStatefulNode)rig.Node).CaptureState(saved);
            if (where == Where.Bridge64) saved["bridge"] = true;
        }
        using var restored = new Rig(saved, where == Where.InProcess ? typeof(Lv2Node) : typeof(BridgedPluginNode));
        Assert.Equal(0, restored.Value("threshold"), 3);
    }

    [Theory]
    [InlineData(Where.InProcess)]
    [InlineData(Where.Bridge64)]
    [InlineData(Where.Bridge32)]
    public void MIDIエフェクトは_ノートを変えて出し_プリセットを読める(Where where)
    {
        using (var rig = new Rig(where, Filter, FilterUri + "passthru", PluginKind.MidiEffect))
        {
            Assert.Equal(["midi", "midiout"], rig.Node.Ports.Select(p => p.Id));
            rig.Run(4, new MidiMessage(100, 0x90, 60, 100));
            var note = Assert.Single(rig.MidiOut, m => m.Command == 0x90);
            Assert.Equal((100, (byte)60, (byte)100), (note.Offset, note.Data1, note.Data2));
        }

        // プログラムチェンジで、プリセットを読み込む。本体の中でもブリッジでも同じ道を通る (ブリッジは、名前の一覧を本体へ渡さない)
        var settings = Settings(where, Filter, FilterUri + "midichord", PluginKind.MidiEffect);
        new ProgramChangeSettings { Mode = ProgramChangeMode.SetProgram }.WriteTo(settings);
        using var chord = new Rig(settings, where == Where.InProcess ? typeof(Lv2Node) : typeof(BridgedPluginNode));
        chord.WaitPrograms(3);
        var count = chord.Plugin.ProgramCount(0);
        if (where == Where.InProcess) Assert.Equal(count, chord.Plugin.GetProgramNames().Count);
        var notes = new HashSet<string>();
        for (int i = 0; i < count; i++)
        {
            chord.Run(1, new MidiMessage(0, 0xC0, (byte)i, 0));
            Assert.True(SpinWait.SpinUntil(() => chord.Plugin.CurrentProgram(0) == i, 5000), $"プログラム {i} に切り替わらない");
            chord.MidiOut.Clear();
            chord.Run(4, new MidiMessage(0, 0x90, 60, 100));
            chord.Run(4, new MidiMessage(0, 0x80, 60, 0));
            var on = chord.MidiOut.Where(m => m.Command == 0x90 && m.Data2 > 0).Select(m => m.Data1).Order().ToList();
            Assert.True(on.Count >= 3, $"プログラム {i}: ノートが {on.Count} 個");
            notes.Add(string.Join(",", on));
        }
        // Triad と Sus2 と Sus4 は、違う和音になる
        Assert.Equal(count, notes.Count);
    }

    [Theory]
    [InlineData(Adl, "https://github.com/jpcima/ADLplug", false)]
    [InlineData(Adl, "https://github.com/jpcima/ADLplug", true)]
    [InlineData(Opn, null, false)]
    [InlineData(Opn, null, true)]
    public void 音源は鳴り_止めると消え_状態とプログラムが使える(string plugin, string? uri, bool bridge)
    {
        uri ??= Assert.Single(Tumiki.Lv2.Lv2Bundle.Load(TestPlugins.Path(plugin)).Plugins).Uri;
        var type = bridge ? typeof(BridgedPluginNode) : typeof(Lv2Node);
        using var rig = new Rig(Settings(plugin, uri, PluginKind.Instrument, bridge), type);
        Assert.True(rig.Plugin.IsInstrument);
        Assert.False(rig.Node.SupportsBypass);

        float Play(Rig r)
        {
            float peak = 0;
            for (int i = 0; i < 100 && peak < 0.001f; i++) peak = r.Run(3, new MidiMessage(0, 0x90, 60, 110));
            return peak;
        }
        Assert.True(Play(rig) > 0.001f, "ノートオンで音が出ない");
        ((IEngineStopAwareNode)rig.Node).OnEngineStopped();
        rig.Run(200);
        Assert.True(rig.Run(5) < 1e-3f, "止めたあとも鳴っている");
        Assert.True(Play(rig) > 0.001f, "止めたあと、もう一度鳴らない");

        var parameter = rig.Plugin.GetParameterValues().First(p => p.Steps == 0 || p.Steps > 4);
        var target = parameter.Value > 0.5 ? 0.0 : 1.0;
        rig.Plugin.SetParameterValue(parameter.Key, target);
        rig.Run(10);
        Assert.Equal(target, rig.Value(parameter.Key), 2);

        var saved = new JsonObject();
        ((IStatefulNode)rig.Node).CaptureState(saved);
        if (bridge) saved["bridge"] = true;
        using var restored = new Rig(saved, type);
        Assert.Null(restored.Plugin.StateWarning);
        restored.Run(10);
        Assert.Equal(target, restored.Value(parameter.Key), 2);
        Assert.True(Play(restored) > 0.001f, "状態を戻したあと鳴らない");
    }

    [Theory]
    [InlineData(Where.Bridge64)]
    [InlineData(Where.Bridge32)]
    public void 専用画面を閉じてもブリッジが落ちず_開き直せる(Where where)
    {
        // dpl の画面は、見えている窓のまま片付けると、ヒープを壊して落ちる (Lv2Ui.Destroy で、先に隠す)
        using var rig = new Rig(where, Dpl, DplUri, PluginKind.Effect);
        var node = (BridgedPluginNode)rig.Node;
        using var closed = new ManualResetEventSlim();
        node.EditorWindowClosed += (_, _) => closed.Set();
        for (var round = 0; round < 3; round++)
        {
            closed.Reset();
            Assert.Null(node.OpenEditorWindow(0));
            // 一度描くまでは落ちないので、少し待つ
            Thread.Sleep(700);
            node.CloseEditorWindow();
            Assert.True(closed.Wait(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken), "閉じた通知が来ません");
            Assert.True(node.IsBridgeAlive);
        }
        Assert.Equal(4, rig.Plugin.GetParameterValues().Count);
    }
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void 倍率を受け取ると宣言していない画面には_表示スケールの倍率を出さない(bool bridge)
    {
        // どちらの画面も ui:scaleFactor を受けると宣言していない (dpl はプラグインの側にだけ書く) ので、倍率を選ばせても効かない
        using (var dpl = new Rig(Settings(Dpl, DplUri, PluginKind.Effect, bridge), bridge ? typeof(BridgedPluginNode) : typeof(Lv2Node)))
            Assert.False(dpl.Plugin.CanSendEditorScale);
        using var adl = new Rig(Settings(Adl, "https://github.com/jpcima/ADLplug", PluginKind.Instrument, bridge), bridge ? typeof(BridgedPluginNode) : typeof(Lv2Node));
        Assert.False(adl.Plugin.CanSendEditorScale);
    }

    [Fact]
    public void DPI非対応の扱いで画面を開くと_プラグインを作り直して値を引き継ぐ()
    {
        // 「Windows に拡大させる」では、画面を DPI 非対応の扱いの中で開く。JUCE 製の画面は、プラグインを作ったときの扱いで倍率を覚えるので、
        // 扱いが違えば作り直す (Lv2Node.PluginForUi)。普通の扱いに戻したら、また作り直す
        using var rig = new Rig(Where.InProcess, Dpl, DplUri, PluginKind.Effect);
        var node = (Lv2Node)rig.Node;
        rig.Plugin.SetParameterValue("threshold", 0.3);

        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                // テストのプロセスの既定の扱いによらないよう、どちらも明示する (-2 = システムの DPI に対応、-1 = DPI 非対応)
                foreach (var unaware in new[] { !node.LoadedDpiUnaware, node.LoadedDpiUnaware })
                {
                    var previous = NativeDpi.SetThreadDpiAwarenessContext(unaware ? -1 : -2);
                    var window = NativeDpi.CreateWindowEx(0, "Static", null, 0x80000000, 0, 0, 400, 300, 0, 0, 0, 0);
                    try
                    {
                        var editor = rig.Plugin.CreateEditor() ?? throw new InvalidOperationException("エディタを作れません");
                        editor.Attach(window, 1);
                        Assert.Equal(unaware, node.LoadedDpiUnaware);
                        rig.Plugin.ReleaseEditor(editor);
                    }
                    finally
                    {
                        NativeDpi.DestroyWindow(window);
                        NativeDpi.SetThreadDpiAwarenessContext(previous);
                    }
                }
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(30)), "画面を開けません");
        Assert.Null(failure);
        Assert.Null(rig.Plugin.Error);
        Assert.Equal(0.3, rig.Value("threshold"), 3);
        Assert.True(rig.Plugin.HasEditor);
    }

    static partial class NativeDpi
    {
        [System.Runtime.InteropServices.LibraryImport("user32.dll")]
        internal static partial nint SetThreadDpiAwarenessContext(nint context);

        [System.Runtime.InteropServices.LibraryImport("user32.dll", EntryPoint = "CreateWindowExW", StringMarshalling = System.Runtime.InteropServices.StringMarshalling.Utf16)]
        internal static partial nint CreateWindowEx(int exStyle, string className, string? name, uint style, int x, int y, int width, int height, nint parent, nint menu, nint instance, nint param);

        [System.Runtime.InteropServices.LibraryImport("user32.dll")]
        [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
        internal static partial bool DestroyWindow(nint window);
    }

    [Fact]
    public void サンプルレートが変わると作り直して_値を引き継ぐ()
    {
        using var rig = new Rig(Where.InProcess, Dpl, DplUri, PluginKind.Effect);
        rig.Plugin.SetParameterValue("threshold", 0.3);
        var latency = ((ILatencyNode)rig.Node).LatencySamples;
        rig.Node.Prepare(new EngineFormat(96000, Rig.Block));
        Assert.Null(rig.Plugin.Error);
        Assert.Equal(0.3, rig.Value("threshold"), 3);
        Assert.NotEqual(latency, ((ILatencyNode)rig.Node).LatencySamples);
    }

    [Fact]
    public void プリセットのファイルを保存して読み込める_別のプラグインのものは断る()
    {
        var folder = Path.Combine(AppContext.BaseDirectory, "Lv2NodeTests");
        Directory.CreateDirectory(folder);
        try
        {
            var file = Path.Combine(folder, "a" + Lv2Node.PresetFileExtension);
            using var rig = new Rig(Where.InProcess, Dpl, DplUri, PluginKind.Effect);
            rig.Plugin.SetParameterValue("threshold", 0.2);
            rig.Plugin.SavePreset(file);
            rig.Plugin.SetParameterValue("threshold", 0.9);
            rig.Plugin.LoadPreset(file);
            Assert.Equal(0.2, rig.Value("threshold"), 3);

            using var other = new Rig(Where.InProcess, Filter, FilterUri + "passthru", PluginKind.MidiEffect);
            Assert.Throws<InvalidDataException>(() => other.Plugin.LoadPreset(file));
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }

    [Fact]
    public async Task スキャンで_64bit版と32bit版が正しいビット数で並ぶ()
    {
        // 64bit 版と 32bit 版の dpl と midifilter (URI が同じなので、フォルダで見分ける)
        var bundles = new Dictionary<int, string[]>
        {
            [64] = [TestPlugins.Path(Dpl), TestPlugins.Path(Filter)],
            [32] = [TestPlugins.Path(Dpl + ".32"), TestPlugins.Path(Filter + ".32")],
        };
        var all = bundles.Values.SelectMany(b => b).ToList();
        bool IsTarget(string path) => all.Any(b => b.Equals(path, StringComparison.OrdinalIgnoreCase));
        var data = Path.Combine(AppContext.BaseDirectory, "Lv2NodeTests-scan");
        try
        {
            var service = new PluginScanService(dataDirectory: data);
            foreach (var p in service.DefaultVst3SearchPaths().Concat(service.DefaultVst2SearchPaths()).Concat(service.DefaultClapSearchPaths()).Concat(service.DefaultLv2SearchPaths()))
                service.DisabledSearchPaths.Add(p);
            foreach (var folder in all.Select(Path.GetDirectoryName).Distinct(StringComparer.OrdinalIgnoreCase))
                service.ExtraSearchPaths.Add(folder!);
            var result = await service.ScanAsync(cancellation: TestContext.Current.CancellationToken);
            Assert.DoesNotContain(result.Failures, f => IsTarget(f.Path));
            foreach (var bits in new[] { 64, 32 })
            {
                // 同じフォルダにほかのバンドルがあっても数えないよう、対象のバンドルだけを見る
                var plugins = result.Plugins.Where(p => p.Format == "LV2" && IsTarget(p.Path) && p.Bitness == bits).ToList();
                Assert.All(plugins, p => Assert.Contains(p.Path, bundles[bits], StringComparer.OrdinalIgnoreCase));
                Assert.Equal(2, plugins.Count(p => p.Kind == PluginKind.Effect));
                Assert.Equal(34, plugins.Count(p => p.Kind == PluginKind.MidiEffect));
            }
        }
        finally
        {
            if (Directory.Exists(data)) Directory.Delete(data, true);
        }
    }
}
