// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Text.Json.Nodes;
using Tumiki.Audio.Engine;
using Tumiki.Audio.Nodes;
using Tumiki.Audio.Session;
using Tumiki.Core.Graph;
using Tumiki.Core.Project;
using Tumiki.Plugins;

namespace Tumiki.Tests;

[Collection("Plugins")]
public class BypassAvailabilityTests
{
    const string ProbeType = "test.bypass-availability";

    sealed class Probe(JsonObject settings) : IAudioNode
    {
        public bool SupportsBypass => settings["instrument"]?.GetValue<bool>() != true;
        public IReadOnlyList<PortInfo> Ports { get; } = settings["inputOnly"]?.GetValue<bool>() == true
            ? [PortInfo.AudioIn("in", "in")]
            : [PortInfo.AudioIn("in", "A/D input 1"), PortInfo.AudioOut("out", "out")];
        public void Prepare(EngineFormat format) { }
        public void Process(ProcessContext context) { }
        public void Dispose() { }
    }

    // 一覧には出さない (出すと、同時に走るノード一覧のテストが、別名や分類の無い種類として拾って失敗する)
    static BypassAvailabilityTests() => NodeRegistry.Register(new NodeTypeInfo(ProbeType, "判定用", "テスト", s => new Probe(s), InPalette: false));

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(true, true, true)]
    public void 同種の入出力がある場合だけバイパスできる(bool input, bool output, bool expected)
    {
        foreach (var kind in new[] { PortKind.Audio, PortKind.Midi })
        {
            var graph = new GraphModel();
            var model = new NodeModel(Guid.NewGuid(), "test", "test");
            graph.AddNode(model);
            List<PortInfo> ports = [];
            if (input) ports.Add(new("in", "in", kind, PortDirection.Input));
            if (output) ports.Add(new("out", "out", kind, PortDirection.Output));
            graph.SetPorts(model.Id, ports);
            Assert.Equal(expected, model.CanBypass);
        }
    }

    [Fact]
    public void 異種の入出力だけではバイパスできない()
    {
        var graph = new GraphModel();
        var model = new NodeModel(Guid.NewGuid(), "test", "test");
        graph.AddNode(model);
        graph.SetPorts(model.Id, [PortInfo.MidiIn("in", "in"), PortInfo.AudioOut("out", "out")]);
        Assert.False(model.CanBypass);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void 音源は補助入力があってもバイパス不可で_ミュートは可能(bool instrument)
    {
        using var session = new GraphSession();
        var model = session.AddNode(ProbeType, 0, 0, new JsonObject { ["instrument"] = instrument });
        Assert.Equal(!instrument, model.CanBypass);
        session.SetNodeMode(model.Id, NodeMode.Bypass);
        Assert.Equal(instrument ? NodeMode.Normal : NodeMode.Bypass, model.Mode);
        session.SetNodeMode(model.Id, NodeMode.Mute);
        Assert.Equal(NodeMode.Mute, model.Mode);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void 旧データの無効なバイパスはミュートとして復元される(bool instrument)
    {
        var document = new NodeDocument
        {
            Id = Guid.NewGuid(), TypeId = ProbeType, Mode = NodeMode.Bypass,
            Settings = new JsonObject { ["instrument"] = instrument, ["inputOnly"] = !instrument },
        };
        using var session = new GraphSession();
        var model = session.AddNode(document);
        Assert.False(model.CanBypass);
        Assert.Equal(NodeMode.Mute, model.Mode);
        using var loaded = new GraphSession();
        loaded.Load(session.Save());
        Assert.Equal(NodeMode.Mute, loaded.Graph.FindNode(model.Id)!.Mode);
    }

    [Fact]
    public void 端子変更でバイパス不能になったらミュートへ移る()
    {
        using var session = new GraphSession();
        var model = session.AddNode(ProbeType, 0, 0);
        session.SetNodeMode(model.Id, NodeMode.Bypass);
        session.UpdateNodeSettings(model.Id, new JsonObject { ["inputOnly"] = true });
        Assert.False(model.CanBypass);
        Assert.Equal(NodeMode.Mute, model.Mode);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void プラグインが見つからなくても保存された音源種別で制限する(bool instrument)
    {
        var settings = new JsonObject { ["path"] = @"Z:\missing-bypass-test\plugin", ["instrument"] = instrument };
        using IAudioNode vst2 = new Vst2Node(settings);
        using IAudioNode vst3 = new Vst3Node(settings);
        Assert.Equal(!instrument, vst2.SupportsBypass);
        Assert.Equal(!instrument, vst3.SupportsBypass);
    }
}
