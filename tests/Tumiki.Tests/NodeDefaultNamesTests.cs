// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Globalization;
using System.Text.Json.Nodes;
using Tumiki.Audio.Control;
using Tumiki.Audio.Nodes;
using Tumiki.Audio.Session;
using Tumiki.Core.Graph;
using Tumiki.Core.Project;
using Tumiki.Plugins;

namespace Tumiki.Tests;

/// <summary>
/// 内蔵ノードの既定名が、プロジェクトを開いたときの表示言語に合うこと。
/// テストは日本語で動くので、英語への置き換えは言語を指定して呼び、<see cref="GraphSession.Load"/> は英語 → 日本語の向きで確かめる。
/// </summary>
public class NodeDefaultNamesTests
{
    static readonly CultureInfo Japanese = CultureInfo.GetCultureInfo("ja");
    static readonly CultureInfo English = CultureInfo.GetCultureInfo("en");

    /// <summary>ファイルに書いて読み直したのと同じ、別のドキュメントにする。</summary>
    static ProjectDocument Reread(ProjectDocument document) => ProjectDocument.FromJson(document.ToJson());

    static string[] PortNames(GraphSession session, Guid id) => [.. session.Graph.FindNode(id)!.Ports.Select(p => p.Name)];

    [Fact]
    public void すべての内蔵ノードの既定名が_どちらの向きにも置き換わる()
    {
        var builtin = NodeRegistry.Types.Where(t => t.InPalette || t.TypeId == SubgraphNode.TypeId).ToList();
        Assert.All(builtin, type =>
        {
            Assert.True(type.NameKey != null, $"NameKey がありません: {type.TypeId}");
            var ja = NodeDefaultNames.Localize(type.TypeId, type.DisplayName, Japanese);
            var en = NodeDefaultNames.Localize(type.TypeId, type.DisplayName, English);
            Assert.Equal(type.DisplayName, ja);
            Assert.NotEqual(ja, en);
            Assert.Equal(ja, NodeDefaultNames.Localize(type.TypeId, en, Japanese));
            Assert.Equal(ja, NodeDefaultNames.Localize(type.TypeId, en)); // 省略すると、今の表示言語
        });
    }

    [Fact]
    public void 利用者が付けた名前と_別の種類の既定名と_プラグインの名前は変えない()
    {
        Assert.Equal("ボーカル", NodeDefaultNames.Localize(GainNode.TypeId, "ボーカル", English));
        Assert.Equal("ゲイン 2", NodeDefaultNames.Localize(GainNode.TypeId, "ゲイン 2", English));
        Assert.Equal("ミキサー", NodeDefaultNames.Localize(GainNode.TypeId, "ミキサー", English));
        Assert.Equal("ゲイン", NodeDefaultNames.Localize(Vst3Node.TypeId, "ゲイン", English));
        Assert.Equal("ゲイン", NodeDefaultNames.Localize("unknown.type", "ゲイン", English));
    }

    [Fact]
    public void 開くと_今の言語の既定名になり_利用者の名前は残り_変更ありにならない()
    {
        var gain = Guid.NewGuid();
        var vocal = Guid.NewGuid();
        var other = Guid.NewGuid();
        var document = new ProjectDocument
        {
            Nodes = [new() { Id = gain, TypeId = GainNode.TypeId, Name = "Gain" }, new() { Id = vocal, TypeId = GainNode.TypeId, Name = "Vocal" }],
            Patches =
            [
                new() { Name = "Patch 1", Nodes = [new() { Id = gain, TypeId = GainNode.TypeId, Name = "Gain" }] },
                new() { Name = "Patch 2", Nodes = [new() { Id = other, TypeId = "fx.compressor", Name = "Compressor" }] },
            ],
            CurrentPatch = 0,
        };
        using var session = new GraphSession();

        Assert.Empty(session.Load(Reread(document)));

        Assert.Equal("ゲイン", session.Graph.FindNode(gain)!.Name);
        Assert.Equal("Vocal", session.Graph.FindNode(vocal)!.Name);
        Assert.False(session.History.IsModified);
        Assert.Equal("Patch 1", session.Patches[0].Name); // パッチの名前は対象外
        session.SwitchPatch(1);
        Assert.Equal("コンプレッサー", session.Graph.FindNode(other)!.Name);
    }

    [Fact]
    public void サブグラフは_入れ子の中の名前とポートの名前も置き換わり_接続は残る()
    {
        using var source = new GraphSession();
        var keyboard = source.AddNode(KeyboardNode.TypeId, 0, 0);
        var split = source.AddNode(MidiSplitNode.TypeId, 100, 0);
        var monitor = source.AddNode(MidiMonitorNode.TypeId, 200, 0);
        var midiIn = monitor.Ports.First(p => p.Direction == PortDirection.Input).Id;
        var keyOut = keyboard.Ports.First(p => p.Direction == PortDirection.Output).Id;
        Assert.Equal(ConnectionCheck.Ok, source.Connect(new(keyboard.Id, keyOut, split.Id, "in")));
        Assert.Equal(ConnectionCheck.Ok, source.Connect(new(split.Id, "low", monitor.Id, midiIn)));
        var inside = source.Group([split.Id]);
        var outside = source.Group([inside.Id]);
        string[] japanese = ["サブグラフ: MIDI 鍵盤の振り分け: MIDI", "サブグラフ: MIDI 鍵盤の振り分け: 低"];
        Assert.Equal(japanese, PortNames(source, outside.Id));

        var document = Reread(source.Save());
        NodeDefaultNames.LocalizeDocument(document, English);

        var saved = document.Nodes.Single(n => n.Id == outside.Id);
        var definition = SubgraphDefinition.Read(saved.Settings);
        Assert.Equal("Subgraph", saved.Name);
        Assert.Equal("Subgraph: MIDI Keyboard Split: MIDI", Assert.Single(definition.Inputs).Name);
        Assert.Equal("Subgraph: MIDI Keyboard Split: Low", Assert.Single(definition.Outputs).Name);
        var nested = SubgraphDefinition.Read(Assert.Single(definition.Nodes).Settings);
        Assert.Equal("MIDI Keyboard Split", Assert.Single(nested.Nodes).Name);

        // 英語のファイルを日本語で開くと、元に戻る
        using var session = new GraphSession();
        Assert.Empty(session.Load(Reread(document)));
        Assert.Equal("サブグラフ", session.Graph.FindNode(outside.Id)!.Name);
        Assert.Equal(japanese, PortNames(session, outside.Id));
        Assert.Equal(2, session.Graph.Connections.Count);
        Assert.Null(((SubgraphNode)session.GetNode(outside.Id)!).Error);
    }

    [Fact]
    public void 変えるものがないサブグラフと_壊れたサブグラフは_設定に触らない()
    {
        static ProjectDocument With(JsonObject settings) => new() { Nodes = [new() { Id = Guid.NewGuid(), TypeId = SubgraphNode.TypeId, Name = "まとめ", Settings = settings }] };
        foreach (var json in new[] { """{"nodes":[]}""", """{"nodes":"broken","inputs":3}""", """{"nodes":[null]}""" })
        {
            var document = With((JsonObject)JsonNode.Parse(json)!);
            NodeDefaultNames.LocalizeDocument(document, English);
            Assert.Equal(json, document.Nodes[0].Settings.ToJsonString());
            Assert.Equal("まとめ", document.Nodes[0].Name);
        }
    }

    [Fact]
    public void 開いたあとに打った名前は_削除を取り消しても変わらない()
    {
        using var session = new GraphSession();
        var gain = session.AddNode(GainNode.TypeId, 0, 0);
        session.History.Execute(new RenameNodeCommand(gain.Id, gain.Name, "Gain"), session);
        session.History.Execute(new RemoveNodesCommand([gain.Id]), session);
        session.History.Undo(session);
        Assert.Equal("Gain", session.Graph.FindNode(gain.Id)!.Name);
    }

    [Fact]
    public void OSCは_既定名のノードならどちらの言語の名前でも届き_改名したノードには既定名で届かない()
    {
        using var session = new GraphSession();
        var meter = session.AddNode(LevelMeterNode.TypeId, 0, 0);
        var renamed = session.AddNode(LevelMeterNode.TypeId, 0, 100, name: "本番用");

        void Mute(string name, double value)
        {
            session.ExternalControl.Enqueue(new ControlCommand(ControlKind.Mute, NodeName: name, Value: value));
            session.PumpControl();
        }

        Mute("Level_Meter", 1);
        Assert.Equal(NodeMode.Mute, meter.Mode);
        Mute("レベルメーター", 0);
        Assert.Equal(NodeMode.Normal, meter.Mode);
        Assert.Equal(NodeMode.Normal, renamed.Mode);
        Mute("本番用", 1);
        Assert.Equal(NodeMode.Mute, renamed.Mode);
        Assert.Equal(NodeMode.Normal, meter.Mode);
    }
}
