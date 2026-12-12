// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Text.Json.Nodes;
using Tumiki.Audio.Engine;
using Tumiki.Audio.Nodes;
using Tumiki.Audio.Session;
using Tumiki.Core.Graph;
using Tumiki.Core.Plugins;
using Tumiki.Plugins;

namespace Tumiki.Tests;

/// <summary>
/// エンジンを止めたときに、音源の声を消すこと。止めたあとに届くノートオフは受け取れないので、
/// 何もしないと、再開したときに、止める前の音が鳴り続ける。実際のプラグインが入っていない環境では飛ばす。
/// </summary>
[Collection("Plugins")]
public class EngineStopTests
{
    static string SynthPath => TestPlugins.Path("SoundCanvasVA.Vst2");
    static string NovaPath => TestPlugins.Path("TdrNova.Vst3");

    static EngineStopTests() => PluginNodes.Register();

    static JsonObject SynthSettings(bool bridge)
    {
        var settings = PluginNodes.CreateSettings(new PluginInfo(SynthPath, "0", "SOUND Canvas VA", "", "", PluginKind.Instrument, 64, "VST2"));
        if (bridge) settings["bridge"] = true;
        return settings;
    }

    static float Peak(ProcessContext ctx) => ctx.AudioOutputs.SelectMany(b => b.Take(ctx.Frames)).Select(Math.Abs).DefaultIfEmpty(0).Max();

    /// <summary>
    /// オルガン (音が減衰しない) のノートを押したまま止め、止めた知らせ (silence を省くと OnEngineStopped) のあと、
    /// MIDI なしで処理したときの音の大きさを返す。
    /// </summary>
    static (float Held, float AfterStop) HoldAndStop(IAudioNode node, Action<IAudioNode>? silence = null)
    {
        node.Prepare(new EngineFormat(48000, 256));
        var ctx = new ProcessContext(0, 2, 1, 0, 256) { Frames = 256, SampleRate = 48000 };

        float Run(int blocks, int measureFrom)
        {
            float peak = 0;
            for (int b = 0; b < blocks; b++)
            {
                node.Process(ctx);
                if (b >= measureFrom) peak = Math.Max(peak, Peak(ctx));
                ctx.MidiInputs[0].Clear();
            }
            return peak;
        }

        ctx.MidiInputs[0].Add(new MidiMessage(0, 0xC0, 19, 0)); // GM の 20 番 (チャーチオルガン)
        Run(20, 20);
        ctx.MidiInputs[0].Add(new MidiMessage(0, 0x90, 60, 100));
        // 1 秒ほど押し続けても、鳴り続けている (減衰しない音色であることの確認)
        var held = Run(200, 180);

        // ここでエンジンが止まり、ノートオフは届かないまま、再開する
        (silence ?? (n => ((IEngineStopAwareNode)n).OnEngineStopped()))(node);
        // SOUND Canvas VA は、声をすぐには切らず、リリースと残響で 1 秒ほどかけて消える。消えたあとの 0.3 秒を測る
        // (知らせないと、ずっと同じ大きさで鳴り続ける)
        var afterStop = Run(300, 240);
        return (held, afterStop);
    }

    [Fact]
    public void VST2の音源は_止めた知らせで_押したままの音が消える()
    {
        Assert.SkipUnless(File.Exists(SynthPath), "SOUND Canvas VA がインストールされていません");
        NodeFactoryContext.SampleRate = 48000;
        using var node = new Vst2Node(SynthSettings(bridge: false));
        Assert.Null(node.Error);

        var (held, afterStop) = HoldAndStop(node);
        Assert.True(held > 0.01f, $"押したままの音が鳴っていない (ピーク {held:F4})");
        Assert.True(afterStop < held / 100, $"止めたあとも音が鳴り続ける (ピーク {afterStop:F6})");
        Assert.Null(node.Control.LastError);
    }

    [Fact]
    public void ブリッジの音源も_止めた知らせで_押したままの音が消える()
    {
        Assert.SkipUnless(File.Exists(SynthPath), "SOUND Canvas VA がインストールされていません");
        NodeFactoryContext.SampleRate = 48000;
        using var node = PluginNodes.Create("VST2", SynthSettings(bridge: true));
        var bridged = Assert.IsType<BridgedPluginNode>(node);
        Assert.True(bridged.IsLoaded, bridged.Error);

        var (held, afterStop) = HoldAndStop(node);
        Assert.True(held > 0.01f, $"押したままの音が鳴っていない (ピーク {held:F4})");
        Assert.True(afterStop < held / 100, $"止めたあとも音が鳴り続ける (ピーク {afterStop:F6})");
        Assert.True(bridged.IsBridgeAlive);
    }

    [Fact]
    public void VST2の音源は_パニックで_押したままの音が消える()
    {
        Assert.SkipUnless(File.Exists(SynthPath), "SOUND Canvas VA がインストールされていません");
        NodeFactoryContext.SampleRate = 48000;
        using var node = new Vst2Node(SynthSettings(bridge: false));
        Assert.Null(node.Error);

        var (held, afterPanic) = HoldAndStop(node, n => ((IPanicAwareNode)n).Panic());
        Assert.True(held > 0.01f, $"押したままの音が鳴っていない (ピーク {held:F4})");
        Assert.True(afterPanic < held / 100, $"パニックのあとも音が鳴り続ける (ピーク {afterPanic:F6})");
        Assert.Null(node.Control.LastError);
    }

    [Fact]
    public void ブリッジの音源も_パニックで_押したままの音が消える()
    {
        Assert.SkipUnless(File.Exists(SynthPath), "SOUND Canvas VA がインストールされていません");
        NodeFactoryContext.SampleRate = 48000;
        using var node = PluginNodes.Create("VST2", SynthSettings(bridge: true));
        var bridged = Assert.IsType<BridgedPluginNode>(node);
        Assert.True(bridged.IsLoaded, bridged.Error);

        var (held, afterPanic) = HoldAndStop(node, n => ((IPanicAwareNode)n).Panic());
        Assert.True(held > 0.01f, $"押したままの音が鳴っていない (ピーク {held:F4})");
        Assert.True(afterPanic < held / 100, $"パニックのあとも音が鳴り続ける (ピーク {afterPanic:F6})");
        Assert.True(bridged.IsBridgeAlive);
    }

    [Fact]
    public void VST3は_止めた知らせで入れ直しても_そのあと音を通す()
    {
        Assert.SkipUnless(File.Exists(NovaPath) || Directory.Exists(NovaPath), "TDR Nova がインストールされていません");
        NodeFactoryContext.SampleRate = 48000;
        using var node = new Vst3Node(PluginNodes.CreateSettings(new PluginInfo(NovaPath, "", "TDR Nova", "", "Fx|EQ", PluginKind.Effect, 64)));
        Assert.Null(node.Error);
        node.Prepare(new EngineFormat(48000, 256));
        var ctx = new ProcessContext(2, 2, 1, 0, 256) { Frames = 256, SampleRate = 48000 };

        float Run(int blocks)
        {
            float peak = 0;
            for (int b = 0; b < blocks; b++)
            {
                for (int c = 0; c < 2; c++)
                    for (int f = 0; f < 256; f++) ctx.AudioInputs[c][f] = 0.5f * MathF.Sin(2 * MathF.PI * 440 * (b * 256 + f) / 48000f);
                node.Process(ctx);
                peak = Math.Max(peak, Peak(ctx));
            }
            return peak;
        }

        Assert.InRange(Run(20), 0.3f, 0.7f);
        node.OnEngineStopped();
        Assert.Null(node.Control.LastError);
        Assert.InRange(Run(20), 0.3f, 0.7f);
    }

    /// <summary>止めた知らせの回数を数える、テスト専用のノード。</summary>
    sealed class StopProbeNode : IEngineStopAwareNode
    {
        public static int Stops;

        public IReadOnlyList<PortInfo> Ports { get; } = [];

        public void Prepare(EngineFormat format) { }

        public void Process(ProcessContext context) { }

        public void OnEngineStopped() => Interlocked.Increment(ref Stops);

        public void Dispose() { }
    }

    [Fact]
    public void エンジンを止めると_ノードに知らせる()
    {
        const string typeId = "test.engine-stop-probe";
        NodeRegistry.Register(new NodeTypeInfo(typeId, "停止の確認", "テスト", _ => new StopProbeNode(), InPalette: false));
        using var session = new GraphSession();
        session.AddNode(typeId, 0, 0);

        var before = Volatile.Read(ref StopProbeNode.Stops);
        session.Stop();
        Assert.Equal(before + 1, Volatile.Read(ref StopProbeNode.Stops));
    }
}
