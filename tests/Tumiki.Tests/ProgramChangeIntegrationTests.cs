// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Text.Json.Nodes;
using Tumiki.Audio.Engine;
using Tumiki.Audio.Nodes;
using Tumiki.Core.Plugins;
using Tumiki.Plugins;
using Tumiki.Plugins.Control;

namespace Tumiki.Tests;

/// <summary>実際のプラグインで、プログラムチェンジの振り分けを確かめる。入っていない環境では飛ばす。</summary>
[Collection("Plugins")]
public class ProgramChangeIntegrationTests
{
    static string Smu3Path => TestPlugins.Path("SMu2000.Vst3");
    static string NovaPath => TestPlugins.Path("TdrNova.Vst3");
    static string ChannelToolsPath => TestPlugins.Path("ChannelTools.Vst2");

    static bool Installed(string path) => Directory.Exists(path) || File.Exists(path);

    static JsonObject Settings(string path, string name, PluginKind kind, string format) =>
        PluginNodes.CreateSettings(new PluginInfo(path, format == "VST2" ? "0" : "", name, "", "", kind, 64, format));

    /// <summary>MIDI を 1 つ入れて数ブロック処理する。</summary>
    static ProcessContext Run(IAudioNode node, int audioIn, int blocks, params MidiMessage[] midi)
    {
        var ctx = new ProcessContext(audioIn, 2, 1, 0, 256) { Frames = 256, SampleRate = 48000 };
        foreach (var m in midi) ctx.MidiInputs[0].Add(m);
        for (int b = 0; b < blocks; b++)
        {
            node.Process(ctx);
            ctx.MidiInputs[0].Clear();
        }
        return ctx;
    }

    static readonly byte[] XgSystemOn = [0xF0, 0x43, 0x10, 0x4C, 0x00, 0x00, 0x7E, 0x00, 0xF7];

    /// <summary>
    /// XG SYSTEM ON を送り、リセットが落ち着くまで約 0.5 秒分処理する。
    /// S-MU2000 は、実機の MU2000 と同じく、プラグインを作り直しても音色などの状態が残る。
    /// 前の実行で変えたプログラムが残ったまま測らないよう、また利用者の普段の状態を変えたまま残さないよう、
    /// S-MU2000 のテストはこれで始めて、これで終える。
    /// </summary>
    static void ResetXg(IAudioNode node)
    {
        var ctx = new ProcessContext(0, 2, 1, 0, 256) { Frames = 256, SampleRate = 48000 };
        Assert.True(ctx.MidiInputs[0].AddSysEx(0, XgSystemOn));
        for (int b = 0; b < 100; b++)
        {
            node.Process(ctx);
            ctx.MidiInputs[0].Clear();
        }
    }

    /// <summary>
    /// そのチャンネルで C4 を鳴らして、音の特徴 (ゼロ交差数) を返す。
    /// 前の音やリバーブの残りが混ざらないよう、全チャンネルの音を止めて十分に待ってから鳴らす。
    /// </summary>
    static int Timbre(IAudioNode node, int channel)
    {
        var silence = Enumerable.Range(0, 16).Select(c => new MidiMessage(0, (byte)(0xB0 | c), 120, 0)).ToArray();
        Run(node, 0, 600, silence);
        var ctx = new ProcessContext(0, 2, 1, 0, 256) { Frames = 256, SampleRate = 48000 };
        ctx.MidiInputs[0].Add(new MidiMessage(0, (byte)(0x90 | channel), 60, 100));
        int zc = 0; float prev = 0;
        for (int b = 0; b < 40; b++)
        {
            node.Process(ctx);
            ctx.MidiInputs[0].Clear();
            foreach (var v in ctx.AudioOutputs[0].Take(256)) { if ((prev < 0) != (v < 0)) zc++; prev = v; }
        }
        Run(node, 0, 120, new MidiMessage(0, (byte)(0x80 | channel), 60, 0));
        return zc;
    }

    [Fact]
    public void VST3のマルチティンバー音源で_チャンネルごとにプログラムが切り替わる()
    {
        Assert.SkipUnless(Installed(Smu3Path), "S-MU2000 (VST3) がインストールされていません");
        NodeFactoryContext.SampleRate = 48000;
        using var node = new Vst3Node(Settings(Smu3Path, "S-MU2000", PluginKind.Instrument, "VST3"));
        node.Prepare(new EngineFormat(48000, 256));
        // 前の実行のプログラムが残っていると、「切り替え前」がすでに 48 になり、音が変わらない (ResetXg を参照)。
        ResetXg(node);
        try
        {
            ChannelProgramChangeCore(node);
        }
        finally
        {
            ResetXg(node);
        }
    }

    static void ChannelProgramChangeCore(Vst3Node node)
    {
        Assert.True(node.HasProgramParameter(0) && node.HasProgramParameter(1));
        Assert.Contains("Ch2", node.ProgramSource(1));   // チャンネル 2 は「Ch2 Program」に対応づく

        // 音の特徴は 1 回ごとに揺れ、初回とプログラム切り替えの直後は特に外れる (プラグイン内部の一時的な揺れ)。
        // そこで、慣らしの測定を捨て、3 回の中央値で比べる。
        int Median(int channel, int discard)
        {
            for (int i = 0; i < discard; i++) Timbre(node, channel);
            var values = Enumerable.Range(0, 3).Select(_ => Timbre(node, channel)).Order().ToList();
            return values[1];
        }

        var ch1Before = Median(0, discard: 1);
        var ch2Before = Median(1, discard: 1);
        Run(node, 0, 4, new MidiMessage(0, 0xC1, 48, 0));  // チャンネル 2 にプログラムチェンジ 48

        // プラグイン自身のプログラム用パラメータの値: チャンネル 2 だけが 48 になり、ほかは 0 のまま
        Assert.Equal(48, node.CurrentProgram(1));
        Assert.All(Enumerable.Range(0, 16).Where(c => c != 1), c => Assert.Equal(0, node.CurrentProgram(c)));

        var ch1After = Median(0, discard: 2);
        var ch2After = Median(1, discard: 1);
        Assert.True(Math.Abs(ch1After - ch1Before) <= ch1Before * 0.1, $"チャンネル 1 の音が変わった: {ch1Before} → {ch1After}");
        Assert.True(Math.Abs(ch2After - ch2Before) > ch2Before * 0.3, $"チャンネル 2 の音が変わらない: {ch2Before} → {ch2After}");
        Assert.Equal(ProgramAction.SetParameter, node.Control.Router.Snapshot()[1].LastAction);
    }

    [Fact]
    public void VST3でプラグインがバンクセレクトを受け付けると_番号にバンクを足さない()
    {
        Assert.SkipUnless(Installed(Smu3Path), "S-MU2000 (VST3) がインストールされていません");
        NodeFactoryContext.SampleRate = 48000;
        using var node = new Vst3Node(Settings(Smu3Path, "S-MU2000", PluginKind.Instrument, "VST3"));
        node.Prepare(new EngineFormat(48000, 256));
        ResetXg(node);
        try
        {
            Run(node, 0, 4, new MidiMessage(0, 0xB0, 0, 0), new MidiMessage(1, 0xB0, 32, 0), new MidiMessage(2, 0xC0, 10, 0));

            var status = node.Control.Router.Snapshot()[0];
            Assert.True(status.BankHandledByPlugin, "S-MU2000 は CC0 を IMidiMapping で受け付けるはず");
            Assert.Equal(10, node.CurrentProgram(0));
        }
        finally
        {
            ResetXg(node);
        }
    }

    [Fact]
    public void VST3のエフェクトでも_MIDIのプログラムチェンジでプリセットが切り替わり_名前がわかる()
    {
        Assert.SkipUnless(Installed(NovaPath), "TDR Nova がインストールされていません");
        NodeFactoryContext.SampleRate = 48000;
        using var node = new Vst3Node(Settings(NovaPath, "TDR Nova", PluginKind.Effect, "VST3"));
        node.Prepare(new EngineFormat(48000, 256));
        Assert.Contains(node.Ports, p => p.Kind == Tumiki.Core.Graph.PortKind.Midi);

        Run(node, 2, 4, new MidiMessage(0, 0xC0, 3, 0));

        Assert.Equal(3, node.CurrentProgram(0));
        Assert.False(string.IsNullOrEmpty(node.ProgramName(0, 3)));
        Assert.Equal("Default", node.ProgramName(0, 0));
    }

    [Fact]
    public void プログラム用パラメータが1つならプリセット_複数ならマルチティンバーの音色とみなす()
    {
        Assert.SkipUnless(Installed(NovaPath) && Installed(Smu3Path), "TDR Nova と S-MU2000 (VST3) が必要です");
        NodeFactoryContext.SampleRate = 48000;

        using (var nova = new Vst3Node(Settings(NovaPath, "TDR Nova", PluginKind.Effect, "VST3")))
        {
            Assert.True(((IPluginNode)nova).ProgramsArePresets);
            // エディタ窓の選択欄は作れるが、VST3 なので既定では隠す
            var count = nova.GetProgramNames().Count;
            Assert.True(ProgramStrip.IsAvailable(true, count));
            Assert.False(ProgramStrip.ShouldShow("VST3", true, count, null));
        }

        using var smu = new Vst3Node(Settings(Smu3Path, "S-MU2000", PluginKind.Instrument, "VST3"));
        Assert.False(((IPluginNode)smu).ProgramsArePresets);
    }

    [Fact]
    public void プログラムマップに登録した状態が_プログラムチェンジで読み込まれる()
    {
        Assert.SkipUnless(Installed(NovaPath), "TDR Nova がインストールされていません");
        NodeFactoryContext.SampleRate = 48000;
        var settings = Settings(NovaPath, "TDR Nova", PluginKind.Effect, "VST3");
        using var node = new Vst3Node(settings);
        node.Prepare(new EngineFormat(48000, 256));

        // プリセット 7 を選んだ状態を保存して、プログラム 100 に割り当てる (プラグインには 100 番のプリセットはない)
        Run(node, 2, 4, new MidiMessage(0, 0xC0, 7, 0));
        Assert.Equal(7, node.CurrentProgram(0));
        var state = Convert.ToBase64String(node.SaveState()!);
        Run(node, 2, 4, new MidiMessage(0, 0xC0, 0, 0));
        Assert.Equal(0, node.CurrentProgram(0));

        new ProgramChangeSettings { Map = [new ProgramMapEntry { Program = 100, Label = "マップ", State = state }] }.WriteTo(settings);
        Assert.True(node.TryApplySettings(settings));
        Run(node, 2, 1, new MidiMessage(0, 0xC0, 100, 0));

        // 読み込みは別のスレッドで行うので、終わるまで待つ (その間もブロックは処理し続ける)
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (node.CurrentProgram(0) != 7 && DateTime.UtcNow < deadline) Run(node, 2, 1);
        Assert.Equal(7, node.CurrentProgram(0));
        Assert.Null(node.Control.LastError);
        Assert.Equal(ProgramAction.LoadMapEntry, node.Control.Router.Snapshot()[0].LastAction);
    }

    [Fact]
    public void VST2でSetProgramを選ぶと_MIDIを受け取らないエフェクトでもプログラムが切り替わる()
    {
        Assert.SkipUnless(File.Exists(ChannelToolsPath), "Channel Tools がインストールされていません");
        NodeFactoryContext.SampleRate = 48000;
        var settings = Settings(ChannelToolsPath, "Channel Tools", PluginKind.Effect, "VST2");
        new ProgramChangeSettings { Mode = ProgramChangeMode.SetProgram }.WriteTo(settings);
        using var node = new Vst2Node(settings);
        node.Prepare(new EngineFormat(48000, 256));
        Assert.Equal(13, node.ProgramCount(0));

        Run(node, 2, 1, new MidiMessage(0, 0xC0, 4, 0));
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (node.CurrentProgram(0) != 4 && DateTime.UtcNow < deadline) Run(node, 2, 1);

        Assert.Equal(4, node.CurrentProgram(0));
        Assert.Equal("3db Boost", node.ProgramName(0, 4));
        Assert.Null(node.Control.LastError);
    }

    [Fact]
    public void MIDIラーンで割り当てたCCがパラメータを動かし_プラグインには渡さない()
    {
        Assert.SkipUnless(File.Exists(ChannelToolsPath), "Channel Tools がインストールされていません");
        NodeFactoryContext.SampleRate = 48000;
        var settings = Settings(ChannelToolsPath, "Channel Tools", PluginKind.Effect, "VST2");
        using var node = new Vst2Node(settings);
        node.Prepare(new EngineFormat(48000, 256));
        var parameter = node.GetParameters()[0];

        // ラーン: 次に届いた CC (ch3 の CC 21) を覚える
        node.Control.Learn.BeginLearn(parameter.Key);
        Run(node, 2, 1, new MidiMessage(0, 0xB2, 21, 64));
        Assert.True(node.Control.Learn.TryTakeLearned(out var channel, out var cc));
        Assert.Equal((2, 21), (channel, cc));

        MidiLearnMap.Write(settings, [new MidiLearnBinding(channel + 1, cc, parameter.Key, parameter.Name)]);
        Assert.True(node.TryApplySettings(settings));
        Run(node, 2, 1, new MidiMessage(0, 0xB2, 21, 127));
        var high = node.SaveState()!;
        Run(node, 2, 1, new MidiMessage(0, 0xB2, 21, 0));
        var low = node.SaveState()!;

        Assert.NotEqual(Convert.ToBase64String(high), Convert.ToBase64String(low)); // CC でパラメータが動いた
    }
}
