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

/// <summary>32bit ブリッジ (別プロセスのホスト) を、実際のプラグインで確かめるテスト。入っていない環境では飛ばす。</summary>
[Collection("Plugins")]
public class BridgeTests
{
    static string Gain32Path => TestPlugins.Path("BitShiftGain.Vst2.32");
    static string Gain64Path => TestPlugins.Path("BitShiftGain.Vst2");

    static JsonObject Settings(string path, int bits, bool bridge = false)
    {
        var settings = PluginNodes.CreateSettings(new PluginInfo(path, "0", "BitShiftGain", "", "", PluginKind.Effect, bits, "VST2"));
        if (bridge) settings["bridge"] = true;
        return settings;
    }

    static float Run(IAudioNode node, int blocks = 20)
    {
        var ctx = new ProcessContext(2, 2, 0, 0, 256) { Frames = 256, SampleRate = 48000 };
        float peak = 0;
        for (int b = 0; b < blocks; b++)
        {
            for (int c = 0; c < 2; c++)
                for (int f = 0; f < 256; f++) ctx.AudioInputs[c][f] = 0.5f * MathF.Sin(2 * MathF.PI * 440 * (b * 256 + f) / 48000f);
            node.Process(ctx);
            peak = Math.Max(peak, ctx.AudioOutputs.SelectMany(a => a.Take(ctx.Frames)).Select(Math.Abs).DefaultIfEmpty(0).Max());
        }
        return peak;
    }

    [Fact]
    public void 三十二ビットのプラグインが別プロセスで動き_音が通る()
    {
        Assert.SkipUnless(File.Exists(Gain32Path), "BitShiftGain32 がインストールされていません");
        NodeFactoryContext.SampleRate = 48000;
        var settings = Settings(Gain32Path, 32);
        Assert.True(BridgedPluginNode.NeedsBridge(settings));

        using var node = PluginNodes.Create("VST2", settings);
        var bridged = Assert.IsType<BridgedPluginNode>(node);
        Assert.Null(bridged.Error);
        Assert.True(bridged.IsLoaded);
        Assert.True(bridged.IsBridgeAlive);
        Assert.Equal(2, node.Ports.Count(p => p.Kind == PortKind.Audio && p.Direction == PortDirection.Input));

        node.Prepare(new EngineFormat(48000, 256));
        Assert.InRange(Run(node), 0.4f, 0.6f);
        Assert.Equal(0, bridged.MissedBlocks);
        Assert.False(bridged.HasEditor); // 画面を持たないことが、ブリッジから伝わる
    }

    [Fact]
    public void ノードの情報は_エディタの有無が無い古い形でも読める()
    {
        // 古いブリッジは hasEditor を返さない。そのときは、今までどおり「エディタを開く」を出すよう true にする
        var json = """{"name":"A","instrument":false,"loaded":true,"latency":0,"ports":[],"audioInputs":2,"audioOutputs":2,"hasMidiOutput":false,"presetFilter":"","presetExtension":""}""";
        Assert.True(Tumiki.Bridge.BridgeJson.Read<Tumiki.Bridge.NodeInfoDto>(System.Text.Encoding.UTF8.GetBytes(json)).HasEditor);
    }

    [Fact]
    public void 六十四ビットのプラグインも_設定で別プロセスにできる()
    {
        Assert.SkipUnless(File.Exists(Gain64Path), "BitShiftGain64 がインストールされていません");
        NodeFactoryContext.SampleRate = 48000;
        var settings = Settings(Gain64Path, 64, bridge: true);

        using var node = PluginNodes.Create("VST2", settings);
        Assert.IsType<BridgedPluginNode>(node);
        node.Prepare(new EngineFormat(48000, 256));
        Assert.InRange(Run(node), 0.4f, 0.6f);
    }

    // テストの一覧を作る時点ではプラグインを引かない (無い環境で一覧づくりが失敗しないよう、キーで渡す)
    public static TheoryData<string> SwitchablePlugins => new()
    {
        "BitShiftGain.Vst2",
        "TdrNova.Vst3",
    };

    static PluginInfo SwitchableInfo(string path) => path.EndsWith(".vst3", StringComparison.OrdinalIgnoreCase)
        ? new PluginInfo(path, "", "TDR Nova", "", "Fx|EQ", PluginKind.Effect, 64)
        : new PluginInfo(path, "0", "BitShiftGain", "", "", PluginKind.Effect, 64, "VST2");

    [Theory]
    [MemberData(nameof(SwitchablePlugins))]
    public void 別プロセスで動かすを_入れて外して入れ直しても_そのたびに作り直される(string plugin)
    {
        // 本体の中のノードが「別プロセスで動かす」を見ずに設定を受け入れていて、2 回目に入れたときにブリッジが起動しなかった
        var path = TestPlugins.Path(plugin);
        PluginNodes.Register();
        var info = SwitchableInfo(path);
        using var session = new Tumiki.Audio.Session.GraphSession();
        var model = session.AddNode(PluginNodes.TypeIdFor(info), 0, 0, PluginNodes.CreateSettings(info), info.Name);
        Assert.IsNotType<BridgedPluginNode>(session.GetNode(model.Id));

        IAudioNode? previous = null;
        foreach (var bridge in new[] { true, false, true })
        {
            var settings = (JsonObject)model.Settings.DeepClone();
            (session.GetNode(model.Id) as IStatefulNode)?.CaptureState(settings);
            settings["bridge"] = bridge;
            session.UpdateNodeSettings(model.Id, settings);

            var node = session.GetNode(model.Id);
            Assert.NotSame(previous, node);
            if (bridge)
            {
                var bridged = Assert.IsType<BridgedPluginNode>(node);
                Assert.True(bridged.IsBridgeAlive, bridged.Error);
            }
            else Assert.IsNotType<BridgedPluginNode>(node);
            previous = node;
        }
    }

    [Fact]
    public void 別プロセスで動かすノードは_ほかの設定を変えても作り直さない()
    {
        // ブリッジの中のノードへ「別プロセスで動かす」を渡すと、中のノードが作り直しを求めてしまう
        Assert.SkipUnless(File.Exists(Gain64Path), "BitShiftGain64 がインストールされていません");
        PluginNodes.Register();
        using var session = new Tumiki.Audio.Session.GraphSession();
        var model = session.AddNode(Vst2Node.TypeId, 0, 0, Settings(Gain64Path, 64, bridge: true), "BitShiftGain");
        var node = Assert.IsType<BridgedPluginNode>(session.GetNode(model.Id));

        var settings = (JsonObject)model.Settings.DeepClone();
        new ProgramChangeSettings { Mode = ProgramChangeMode.Ignore }.WriteTo(settings);
        session.UpdateNodeSettings(model.Id, settings);
        Assert.Same(node, session.GetNode(model.Id));
    }

    [Fact]
    public void パラメータ一覧は_直接でもブリッジ経由でも読めて_値を変えられる()
    {
        Assert.SkipUnless(File.Exists(Gain64Path) && File.Exists(Gain32Path), "BitShiftGain がインストールされていません");
        NodeFactoryContext.SampleRate = 48000;
        foreach (var (path, bits, bridge) in new[] { (Gain64Path, 64, false), (Gain32Path, 32, false) })
        {
            using var node = (IPluginNode)PluginNodes.Create("VST2", Settings(path, bits, bridge));
            Assert.Equal(bits == 32, node is BridgedPluginNode);
            var values = node.GetParameterValues();
            Assert.NotEmpty(values);
            var first = values[0];
            node.SetParameterValue(first.Key, 0.25);
            Assert.Equal(0.25, node.GetParameterValues()[0].Value, 2);
        }
    }

    [Fact]
    public void 状態を取り出して_別のノードに戻せる()
    {
        Assert.SkipUnless(File.Exists(Gain32Path), "BitShiftGain32 がインストールされていません");
        NodeFactoryContext.SampleRate = 48000;
        using var first = (BridgedPluginNode)PluginNodes.Create("VST2", Settings(Gain32Path, 32));
        var saved = new JsonObject();
        first.CaptureState(saved);
        Assert.True(saved.Count > 0);

        var settings = Settings(Gain32Path, 32);
        foreach (var (key, value) in saved) settings[key] = value?.DeepClone();
        using var second = (BridgedPluginNode)PluginNodes.Create("VST2", settings);
        second.Prepare(new EngineFormat(48000, 256));
        Assert.Null(second.Error);
        Assert.InRange(Run(second), 0.4f, 0.6f);
    }

    [Fact]
    public void ホストが落ちても本体は落ちず_無音になり_再起動で戻る()
    {
        Assert.SkipUnless(File.Exists(Gain32Path), "BitShiftGain32 がインストールされていません");
        NodeFactoryContext.SampleRate = 48000;
        using var node = (BridgedPluginNode)PluginNodes.Create("VST2", Settings(Gain32Path, 32));
        node.Prepare(new EngineFormat(48000, 256));
        Assert.InRange(Run(node), 0.4f, 0.6f);

        foreach (var p in System.Diagnostics.Process.GetProcessesByName("Tumiki.PluginHost"))
        {
            try
            {
                if (p.MainModule?.FileName.Contains(@"PluginHost_x86\", StringComparison.OrdinalIgnoreCase) == true) p.Kill();
            }
            catch (Exception)
            {
                // 権限がないなど: そのプロセスは対象外
            }
        }
        Thread.Sleep(500);

        Assert.False(node.IsBridgeAlive);
        Assert.Equal(0f, Run(node, 3)); // 落ちた後は、例外を出さずに無音になる

        node.Restart();
        Assert.True(node.IsBridgeAlive);
        node.Prepare(new EngineFormat(48000, 256));
        Assert.InRange(Run(node), 0.4f, 0.6f);
    }

    // ---- 32bit の VST3 (ConvologyXT.vst3 の x86 版) ----

    static string Convology32Vst3 => TestPlugins.Path("ConvologyXT.Vst3.32");

    /// <summary>スキャンで、32bit の VST3 の classId などを調べて、ノードの設定を作る。</summary>
    static async Task<JsonObject> Vst3SettingsAsync()
    {
        var path = Convology32Vst3;
        var service = new PluginScanService(dataDirectory: Path.Combine(AppContext.BaseDirectory, "BridgeTests-scan"));
        TestPlugins.AddSearchFolder(service, path);
        var result = await service.ScanAsync(cancellation: TestContext.Current.CancellationToken);
        var info = result.Plugins.First(p => p.Bitness == 32 && p.Format == "VST3" && p.Path.Equals(path, StringComparison.OrdinalIgnoreCase));
        return PluginNodes.CreateSettings(info);
    }

    [Fact]
    public async Task 三十二ビットのVST3が別プロセスで動き_状態とパラメータとエディタが使える()
    {
        Assert.SkipUnless(Directory.Exists(Convology32Vst3) || File.Exists(Convology32Vst3), "ConvologyXT (32bit の VST3) がありません");
        NodeFactoryContext.SampleRate = 48000;
        var settings = await Vst3SettingsAsync();
        Assert.True(BridgedPluginNode.NeedsBridge(settings));

        using var node = (BridgedPluginNode)PluginNodes.Create("VST3", settings);
        Assert.Null(node.Error);
        Assert.True(node.IsLoaded);
        Assert.True(node.IsBridgeAlive);
        Assert.True(node.HasEditor);
        Assert.Equal(2, node.Ports.Count(p => p.Kind == PortKind.Audio && p.Direction == PortDirection.Input));
        node.Prepare(new EngineFormat(48000, 256));
        Run(node); // 処理が止まらずに通ること (音が出るかは、IR を読み込んでいるかによる)
        Assert.Equal(0, node.MissedBlocks);
        Assert.True(node.IsBridgeAlive);

        // パラメータ: 読めて、値を変えられる
        var values = node.GetParameterValues();
        Assert.NotEmpty(values);
        var target = values.First(v => v.Steps == 0);
        node.SetParameterValue(target.Key, 0.3);
        Assert.Equal(0.3, node.GetParameterValues().First(v => v.Key == target.Key).Value, 2);

        // 状態: 取り出して、別のブリッジのノードに戻すと、値が戻る
        var saved = new JsonObject();
        node.CaptureState(saved);
        Assert.True(saved["state"] is not null);
        var restoredSettings = (JsonObject)settings.DeepClone();
        foreach (var (key, value) in saved) restoredSettings[key] = value?.DeepClone();
        using var restored = (BridgedPluginNode)PluginNodes.Create("VST3", restoredSettings);
        Assert.Null(restored.Error);
        Assert.Equal(0.3, restored.GetParameterValues().First(v => v.Key == target.Key).Value, 2);
    }

    [Fact]
    public async Task ブリッジ側のエディタ窓は_開閉でき_閉じた通知が来る()
    {
        Assert.SkipUnless(File.Exists(Gain32Path) && (Directory.Exists(Convology32Vst3) || File.Exists(Convology32Vst3)), "32bit のプラグインがありません");
        NodeFactoryContext.SampleRate = 48000;
        var settings = await Vst3SettingsAsync();
        using var node = (BridgedPluginNode)PluginNodes.Create("VST3", settings);
        Assert.Null(node.Error);

        using var closed = new ManualResetEventSlim();
        node.EditorWindowClosed += (_, _) => closed.Set();

        // 親の窓なし (0) で開く。本体の窓を親にする経路は、画面で確かめる
        Assert.Null(node.OpenEditorWindow(0));
        Assert.True(node.IsEditorWindowOpen);
        Assert.Null(node.OpenEditorWindow(0)); // 開いたままもう一度呼んでも、窓は 1 つ

        node.CloseEditorWindow();
        Assert.True(closed.Wait(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken), "閉じた通知が来ません");
        Assert.False(node.IsEditorWindowOpen);

        // 閉じたあとに開き直せる
        closed.Reset();
        Assert.Null(node.OpenEditorWindow(0));
        Assert.True(node.IsEditorWindowOpen);
        node.CloseEditorWindow();
        Assert.True(closed.Wait(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task ブリッジの再起動のあとも_補助の入力などの接続の情報は新しいブリッジに届く()
    {
        // 補助の入力は、つながったときだけ受け渡すので、再起動で接続の情報が失われると、サイドチェインが無音になる。
        // ここでは、接続を知らせてから再起動しても、そのまま処理を続けられることを確かめる。
        Assert.SkipUnless(Directory.Exists(Convology32Vst3) || File.Exists(Convology32Vst3), "ConvologyXT (32bit の VST3) がありません");
        NodeFactoryContext.SampleRate = 48000;
        var settings = await Vst3SettingsAsync();
        using var node = (BridgedPluginNode)PluginNodes.Create("VST3", settings);
        node.OnConnectionsChanged(new HashSet<string> { "in1", "in2" }, new HashSet<string> { "out1", "out2" });
        node.Restart();
        Assert.True(node.IsBridgeAlive);
        node.Prepare(new EngineFormat(48000, 256));
        Run(node);
        Assert.Equal(0, node.MissedBlocks);
    }
}
