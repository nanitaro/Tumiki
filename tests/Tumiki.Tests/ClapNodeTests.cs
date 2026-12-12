// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Text.Json.Nodes;
using Tumiki.Audio.Engine;
using Tumiki.Audio.Nodes;
using Tumiki.Clap;
using Tumiki.Core.Graph;
using Tumiki.Core.Plugins;
using Tumiki.Plugins;
using Tumiki.Plugins.Scanning;

namespace Tumiki.Tests;

/// <summary>
/// 実際の CLAP プラグイン (S-MU2000 の CLAP 版。Yamaha MU2000 のソフト音源) を使うテスト。入っていない環境では飛ばす。
/// .clap には「S-MU2000」(音源) と「S-MU2000 FX」(エフェクト) の 2 つが入っている。ROM は、.clap の隣の roms フォルダを見る。
/// VST3 版の S-MU2000 のテストと同時に動かさない ([Collection("Plugins")])。
/// </summary>
[Collection("Plugins")]
public class ClapNodeTests
{
    static string SynthPath => TestPlugins.Path("SMu2000.Clap");

    static bool Installed => File.Exists(SynthPath);

    static byte[] GmOn => [0xF0, 0x7E, 0x7F, 0x09, 0x01, 0xF7];

    /// <summary>音源 (FX ではない方) の設定。</summary>
    static JsonObject Settings()
    {
        string id;
        using (var module = ClapModule.Acquire(SynthPath)) id = module.GetDescriptors().First(d => d.IsInstrument).Id;
        return PluginNodes.CreateSettings(new PluginInfo(SynthPath, id, "S-MU2000", "tarboh", "instrument", PluginKind.Instrument, 64, "CLAP"));
    }

    sealed class Rig : IDisposable
    {
        public const int Block = 512;

        public ClapNode Node { get; }

        public ProcessContext Context { get; }

        public Rig(JsonObject? settings = null)
        {
            NodeFactoryContext.SampleRate = 48000;
            Node = new ClapNode(settings ?? Settings());
            Assert.Null(Node.Error);
            Node.Prepare(new EngineFormat(48000, Block));
            int Count(PortKind kind, PortDirection direction) => Node.Ports.Count(p => p.Kind == kind && p.Direction == direction);
            Context = new ProcessContext(Count(PortKind.Audio, PortDirection.Input), Count(PortKind.Audio, PortDirection.Output),
                Count(PortKind.Midi, PortDirection.Input), Count(PortKind.Midi, PortDirection.Output), Block) { Frames = Block, SampleRate = 48000 };
        }

        public void Dispose() => Node.Dispose();

        /// <summary>blocks ブロック処理して、出力のピークを返す。最初のブロックの先頭で、port に messages を送る。</summary>
        public float Run(int blocks, int port = 0, params MidiMessage[] messages)
        {
            foreach (var m in messages) Context.MidiInputs[port].Add(m);
            float peak = 0;
            for (int b = 0; b < blocks; b++)
            {
                Node.Process(Context);
                foreach (var midi in Context.MidiInputs) midi.Clear();
                foreach (var output in Context.AudioOutputs)
                    foreach (var v in output.AsSpan(0, Block)) peak = Math.Max(peak, Math.Abs(v));
            }
            return peak;
        }

        public void SendSysEx(byte[] data)
        {
            Context.MidiInputs[0].AddSysEx(0, data);
            Run(1);
        }

        /// <summary>
        /// ノートを鳴らして、音が出るまで (最大 maxBlocks ブロック) 処理する。出たときのピークを返す (出なければ 0)。
        /// 音源が起動を終えるまでは鳴らないことがあるので、鳴るまで何度か鳴らし直す。
        /// </summary>
        public float PlayUntilSound(int port, int channel, int maxBlocks = 1200)
        {
            for (int done = 0; done < maxBlocks; done += 50)
            {
                var peak = Run(50, port, new MidiMessage(0, (byte)(0x90 | channel), 60, 110));
                Run(1, port, new MidiMessage(0, (byte)(0x80 | channel), 60, 0));
                if (peak > 0.001f) return peak;
            }
            return 0;
        }

        /// <summary>音が消えるまで (最大 maxBlocks ブロック) 処理する。</summary>
        public void WaitSilence(int maxBlocks = 400)
        {
            for (int done = 0; done < maxBlocks; done += 10)
                if (Run(10) < 1e-4f) return;
        }
    }

    [Fact]
    public void 音源はMIDIで鳴り_ポートが自動で作られる()
    {
        Assert.SkipUnless(Installed, "S-MU2000 (CLAP) がありません");
        using var rig = new Rig();
        var node = rig.Node;

        Assert.Equal("CLAP", node.Format);
        Assert.True(node.IsInstrument);
        Assert.False(node.SupportsBypass);
        Assert.Equal("midi", node.Ports.First(p => p.Kind == PortKind.Midi && p.Direction == PortDirection.Input).Id);
        Assert.True(node.Ports.Count(p => p.Kind == PortKind.Audio && p.Direction == PortDirection.Output) >= 2);
        // 音源のメインの入力は出さない。補助の入力 (A/D 入力) は、ポートの名前を付けて出す (VST3 版と同じ)
        var inputs = node.Ports.Where(p => p.Kind == PortKind.Audio && p.Direction == PortDirection.Input).ToList();
        Assert.DoesNotContain(inputs, p => p.Id is "in1" or "in2");
        Assert.All(inputs, p => Assert.False(int.TryParse(p.Name, out _), $"補助の入力の名前が番号だけ: {p.Name}"));

        var peak = rig.PlayUntilSound(port: 0, channel: 0);
        Assert.True(peak > 0.001f, "ノートオンで音が出ない");

        // S-MU2000 は preset-discovery も preset-load も持たないので、一覧作りは始まらず、プリセット (プログラム) は空のまま
        Assert.True(node.PresetIndexing.IsCompleted);
        Assert.Equal(0, node.Presets.Count);
        Assert.Empty(node.GetProgramNames());
        Assert.Equal(-1, node.CurrentProgram(0));
    }

    [Fact]
    public void MIDIのポートがノートのポートごとに出て_2つ目のポートのノートでも鳴る()
    {
        Assert.SkipUnless(Installed, "S-MU2000 (CLAP) がありません");
        using var rig = new Rig();
        var ports = rig.Node.Ports.Where(p => p.Kind == PortKind.Midi && p.Direction == PortDirection.Input).ToList();
        Assert.True(ports.Count >= 2, $"MIDI のポートが {ports.Count} 個しかない");
        Assert.Equal(["midi", .. Enumerable.Range(2, ports.Count - 1).Select(i => $"midi{i}")], ports.Select(p => p.Id));

        // 起動を待ってから、2 つ目のポート (パート 17〜32) だけに送る
        Assert.True(rig.PlayUntilSound(port: 0, channel: 0) > 0.001f, "最初のポートで音が出ない");
        rig.WaitSilence();
        Assert.True(rig.PlayUntilSound(port: 1, channel: 0, maxBlocks: 200) > 0.001f, "2 つ目のポートのノートで音が出ない");
    }

    [Fact]
    public void GMオンのSysExを渡しても鳴る()
    {
        Assert.SkipUnless(Installed, "S-MU2000 (CLAP) がありません");
        using var rig = new Rig();
        Assert.True(rig.PlayUntilSound(0, 0) > 0.001f);
        rig.SendSysEx(GmOn);
        rig.Run(200); // リセットの処理を待つ
        Assert.True(rig.PlayUntilSound(0, 0, maxBlocks: 400) > 0.001f, "GM オンのあと音が出ない");
    }

    [Fact]
    public void エンジンを止めると_鳴っていた声が消える()
    {
        Assert.SkipUnless(Installed, "S-MU2000 (CLAP) がありません");
        using var rig = new Rig();
        Assert.True(rig.PlayUntilSound(0, 0) > 0.001f);
        rig.WaitSilence();

        // ノートオフは送らずに止める (止めたあとのノートオフは届かない)
        Assert.True(rig.Run(20, 0, new MidiMessage(0, 0x90, 60, 110)) > 0.001f);
        rig.Node.OnEngineStopped();
        // リリースと残響で消えるまで、1 秒ほどかかる (VST3 版と同じ仕様)。2 秒待てば消えている
        rig.Run(190);
        Assert.True(rig.Run(10) < 1e-3f, "止めたあとも声が鳴り続けている");
    }

    [Fact]
    public void パラメータを読み書きでき_状態を保存して戻せる()
    {
        Assert.SkipUnless(Installed, "S-MU2000 (CLAP) がありません");
        var settings = Settings();
        string? key = null;
        double target = 0;
        using (var rig = new Rig(settings))
        {
            var node = rig.Node;
            var writable = node.GetParameters().Select(p => p.Key).ToHashSet();
            var values = node.GetParameterValues();
            Assert.All(values, v => Assert.InRange(v.Value, 0, 1));
            // 読み書きできるパラメータがあれば、1 つ値を変える (処理していないので、flush で渡る)
            if (values.FirstOrDefault(v => writable.Contains(v.Key) && v.Steps is 0 or > 4) is { } parameter)
            {
                key = parameter.Key;
                target = parameter.Value > 0.5 ? 0.25 : 0.75;
                node.SetParameterValue(key, target);
                var step = parameter.Steps > 0 ? 1.0 / parameter.Steps : 0.01;
                Assert.InRange(node.GetParameterValues().First(v => v.Key == key).Value, target - step, target + step);
            }

            node.CaptureState(settings);
            Assert.False(string.IsNullOrEmpty(settings["state"]?.GetValue<string>()));
        }

        using var restored = new Rig(settings);
        Assert.Null(restored.Node.StateWarning);
        if (key != null)
            Assert.InRange(restored.Node.GetParameterValues().First(v => v.Key == key).Value, target - 0.05, target + 0.05);
        Assert.True(restored.PlayUntilSound(0, 0) > 0.001f, "状態を戻したあと音が出ない");
    }

    [Fact]
    public void プリセットのファイルを保存して読み込め_別のプラグインのものは断る()
    {
        Assert.SkipUnless(Installed, "S-MU2000 (CLAP) がありません");
        var dir = Path.Combine(AppContext.BaseDirectory, "ClapNodeTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            using var rig = new Rig();
            var file = Path.Combine(dir, "a" + ClapNode.PresetFileExtension);
            rig.Node.SavePreset(file);
            rig.Node.LoadPreset(file);

            var bytes = File.ReadAllBytes(file);
            bytes[12] ^= 0x20; // プラグイン ID の 1 文字目を変える
            var other = Path.Combine(dir, "b" + ClapNode.PresetFileExtension);
            File.WriteAllBytes(other, bytes);
            Assert.Throws<InvalidDataException>(() => rig.Node.LoadPreset(other));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void 破棄すると_DLLを手放す()
    {
        Assert.SkipUnless(Installed, "S-MU2000 (CLAP) がありません");
        NodeFactoryContext.SampleRate = 48000;
        var settings = Settings();
        var before = ClapModule.LoadedCount;
        var first = new ClapNode(settings);
        var second = new ClapNode(settings);
        Assert.Null(first.Error);
        Assert.Null(second.Error);
        Assert.Equal(before + 1, ClapModule.LoadedCount); // 同じファイルは使い回す
        first.Dispose();
        Assert.Equal(before + 1, ClapModule.LoadedCount);
        second.Dispose();
        Assert.Equal(before, ClapModule.LoadedCount);
    }

    [Fact]
    public async Task スキャンでCLAPが見つかる()
    {
        Assert.SkipUnless(Installed, "S-MU2000 (CLAP) がありません");
        var data = Path.Combine(AppContext.BaseDirectory, "ClapNodeTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(data);
        try
        {
            var scanner = new PluginScanService(dataDirectory: data);
            // 既定のフォルダは外して、S-MU2000 のフォルダだけを探す (時間を短くするため)
            scanner.DisabledSearchPaths.AddRange(scanner.DefaultVst3SearchPaths());
            scanner.DisabledSearchPaths.AddRange(scanner.DefaultVst2SearchPaths());
            scanner.DisabledSearchPaths.AddRange(scanner.DefaultClapSearchPaths());
            scanner.ExtraSearchPaths.Add(Path.GetDirectoryName(SynthPath)!);
            var result = await scanner.ScanAsync(cancellation: TestContext.Current.CancellationToken);

            var clap = result.Plugins.Where(p => p.Format == "CLAP").ToList();
            Assert.Contains(clap, p => p.Name == "S-MU2000" && p.Kind == PluginKind.Instrument && p.Bitness == 64 && p.ClassId == "io.github.tarboh.s-mu2000");
            Assert.Contains(clap, p => p.Name == "S-MU2000 FX" && p.Kind == PluginKind.Effect);
            Assert.Equal(ClapNode.TypeId, PluginNodes.TypeIdFor(clap[0]));
        }
        finally
        {
            Directory.Delete(data, recursive: true);
        }
    }

    [Fact]
    public void ブリッジでも動く()
    {
        Assert.SkipUnless(Installed, "S-MU2000 (CLAP) がありません");
        NodeFactoryContext.SampleRate = 48000;
        var settings = Settings();
        settings["bridge"] = true;
        using var node = (IPluginNode)PluginNodes.Create("CLAP", settings);
        Assert.IsType<BridgedPluginNode>(node);
        Assert.True(node.IsLoaded, node.Error);
        Assert.Equal("CLAP", node.Format);
        Assert.True(node.IsInstrument);
        Assert.NotNull(node.SaveState());
    }
}
