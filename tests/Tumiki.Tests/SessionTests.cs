// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Text.Json.Nodes;
using Tumiki.Audio.Nodes;
using Tumiki.Audio.Session;
using Tumiki.Core.Devices;
using Tumiki.Core.Graph;
using Tumiki.Core.Project;

namespace Tumiki.Tests;

/// <summary>デバイスを開かずにできる GraphSession の操作。</summary>
public class SessionTests
{
    [Fact]
    public void ノードの設定でポートの数が決まる()
    {
        using var session = new GraphSession();
        var node = session.AddNode(GainNode.TypeId, 0, 0, new JsonObject { ["channels"] = 3 });

        Assert.Equal(3, node.Inputs.Count());
        Assert.Equal(3, node.Outputs.Count());
    }

    [Fact]
    public void ポートが変わる設定変更でノードが作り直され_外れた接続が返る()
    {
        using var session = new GraphSession();
        var tone = session.AddNode(TestToneNode.TypeId, 0, 0);
        var gain = session.AddNode(GainNode.TypeId, 100, 0);
        Assert.Equal(ConnectionCheck.Ok, session.Connect(new(tone.Id, "out1", gain.Id, "in1")));
        Assert.Equal(ConnectionCheck.Ok, session.Connect(new(tone.Id, "out2", gain.Id, "in2")));
        var before = session.GetNode(gain.Id);

        // ゲインの値だけの変更はそのまま反映する
        Assert.Empty(session.UpdateNodeSettings(gain.Id, new JsonObject { ["channels"] = 2, ["gainDb"] = -6.0 }));
        Assert.Same(before, session.GetNode(gain.Id));

        // チャンネル数の変更は作り直し
        var removed = session.UpdateNodeSettings(gain.Id, new JsonObject { ["channels"] = 1 });
        Assert.NotSame(before, session.GetNode(gain.Id));
        Assert.Single(removed);
        Assert.Single(session.Graph.Connections);
    }

    [Fact]
    public void 保存して読み込むと同じグラフに戻る()
    {
        using var session = new GraphSession();
        var device = new AudioDeviceRef(AudioApi.WasapiShared, "{id}", "スピーカー");
        var input = session.AddNode(AudioInputNode.TypeId, 10, 20, new JsonObject { ["channels"] = 1 });
        var output = session.AddNode(AudioOutputNode.TypeId, 300, 20);
        NodeSettings.Set(output.Settings, "device", device);
        session.UpdateNodeSettings(output.Id, output.Settings);
        session.Connect(new(input.Id, "out1", output.Id, "in1"));
        session.ApplySettings(new AudioSettings { SampleRate = 44100, BlockSize = 128, MasterDevice = device });

        var json = session.Save().ToJson();
        using var loaded = new GraphSession();
        var warnings = loaded.Load(ProjectDocument.FromJson(json));

        Assert.Empty(warnings);
        Assert.Equal(2, loaded.Graph.Nodes.Count);
        Assert.Single(loaded.Graph.Connections);
        Assert.Equal(44100, loaded.Settings.SampleRate);
        Assert.Equal(device, loaded.Settings.MasterDevice);
        var loadedOutput = loaded.Graph.FindNode(output.Id)!;
        Assert.Equal(device, NodeSettings.GetAudioDevice(loadedOutput.Settings));
        Assert.Equal(300, loadedOutput.X);
    }

    static readonly AudioDeviceRef s_master = new(AudioApi.WasapiShared, "{master}", "マスター");

    static GraphSession CreateSessionWithMaster()
    {
        var session = new GraphSession();
        session.ApplySettings(new AudioSettings { MasterDevice = s_master });
        return session;
    }

    [Fact]
    public void 出力ノードの2つ目は_マスターと同じデバイスを個別に指す()
    {
        using var session = CreateSessionWithMaster();
        var first = session.AddNode(AudioOutputNode.TypeId, 0, 0);
        var second = session.AddNode(AudioOutputNode.TypeId, 100, 0);

        Assert.Null(NodeSettings.GetAudioDevice(first.Settings));
        Assert.Equal(s_master, NodeSettings.GetAudioDevice(second.Settings));
    }

    [Fact]
    public void マスター出力を移すと_元のノードは個別の出力先になり_取り消し1回で戻る()
    {
        using var session = CreateSessionWithMaster();
        var first = session.AddNode(AudioOutputNode.TypeId, 0, 0);
        var second = session.AddNode(AudioOutputNode.TypeId, 100, 0);

        var changed = session.SetMasterOutput(second.Id);

        Assert.Equal([first.Id], changed);
        Assert.Equal(s_master, NodeSettings.GetAudioDevice(first.Settings));
        Assert.Null(NodeSettings.GetAudioDevice(second.Settings));

        session.History.Undo(session);
        Assert.Null(NodeSettings.GetAudioDevice(first.Settings));
        Assert.Equal(s_master, NodeSettings.GetAudioDevice(second.Settings));

        session.History.Redo(session);
        Assert.Equal(s_master, NodeSettings.GetAudioDevice(first.Settings));
        Assert.Null(NodeSettings.GetAudioDevice(second.Settings));
    }

    [Fact]
    public void マスター出力が複数ある保存ファイルは_最初の1つだけ残す()
    {
        var first = new NodeDocument { Id = Guid.NewGuid(), TypeId = AudioOutputNode.TypeId, Name = "出力1" };
        var second = new NodeDocument { Id = Guid.NewGuid(), TypeId = AudioOutputNode.TypeId, Name = "出力2" };
        var doc = new ProjectDocument { Audio = new AudioSettings { MasterDevice = s_master }, Nodes = [first, second] };
        using var session = new GraphSession();

        session.Load(doc);

        Assert.Null(NodeSettings.GetAudioDevice(session.Graph.FindNode(first.Id)!.Settings));
        Assert.Equal(s_master, NodeSettings.GetAudioDevice(session.Graph.FindNode(second.Id)!.Settings));
    }

    [Fact]
    public void 貼り付けるマスター出力は_すでにあれば個別の出力先にする()
    {
        using var session = CreateSessionWithMaster();
        session.AddNode(AudioOutputNode.TypeId, 0, 0);
        var pasted = new NodeDocument { Id = Guid.NewGuid(), TypeId = AudioOutputNode.TypeId, Name = "出力" };

        session.LimitMasterOutputs([pasted], includeExisting: true);

        Assert.Equal(s_master, NodeSettings.GetAudioDevice(pasted.Settings));
    }

    static readonly AudioDeviceRef s_asioMaster = new(AudioApi.Asio, "Test ASIO", "Test ASIO");

    [Fact]
    public void マスター入力は_マスターがASIOのときだけ_マスターを入力として開かせる()
    {
        using var session = new GraphSession();
        session.ApplySettings(new AudioSettings { MasterDevice = s_asioMaster });
        var input = session.AddNode(AudioInputNode.TypeId, 0, 0, new JsonObject { ["useMaster"] = true });

        Assert.True(Assert.IsType<AudioInputNode>(session.GetNode(input.Id)).UsesMasterInput);
        Assert.Equal(s_asioMaster, Assert.Single(session.CollectRequirements().AudioInputs));

        session.ApplySettings(new AudioSettings { MasterDevice = s_master });
        Assert.Empty(session.CollectRequirements().AudioInputs);
    }

    [Fact]
    public void マスター入力のときは_保存されている個別のデバイスを開かない()
    {
        using var session = CreateSessionWithMaster();
        var device = new AudioDeviceRef(AudioApi.WasapiShared, "{mic}", "マイク");
        var settings = new JsonObject { ["useMaster"] = true };
        NodeSettings.Set(settings, "device", device);
        session.AddNode(AudioInputNode.TypeId, 0, 0, settings);

        Assert.Empty(session.CollectRequirements().AudioInputs);
    }

    [Fact]
    public void useMasterのない入力ノードは_今までどおり_デバイスなしなら何も開かない()
    {
        using var session = new GraphSession();
        session.ApplySettings(new AudioSettings { MasterDevice = s_asioMaster });
        var input = session.AddNode(AudioInputNode.TypeId, 0, 0);

        Assert.False(Assert.IsType<AudioInputNode>(session.GetNode(input.Id)).UsesMasterInput);
        Assert.Empty(session.CollectRequirements().AudioInputs);
    }

    [Fact]
    public void マスター入力は保存して読み込むと残り_取り消しで戻る()
    {
        using var session = CreateSessionWithMaster();
        var input = session.AddNode(AudioInputNode.TypeId, 0, 0);
        var after = (JsonObject)input.Settings.DeepClone();
        after["useMaster"] = true;
        session.History.Execute(new NodeSettingsCommand(input.Id, input.Settings, after), session);

        using var loaded = new GraphSession();
        loaded.Load(ProjectDocument.FromJson(session.Save().ToJson()));
        Assert.True(AudioInputNode.IsMasterInput(loaded.Graph.FindNode(input.Id)!.Settings));

        session.History.Undo(session);
        Assert.False(AudioInputNode.IsMasterInput(session.Graph.FindNode(input.Id)!.Settings));
    }

    [Fact]
    public void 未知のノードは警告を出して読み飛ばす()
    {
        var doc = new ProjectDocument
        {
            Nodes = [new NodeDocument { Id = Guid.NewGuid(), TypeId = "unknown.type", Name = "なぞ" }],
        };
        using var session = new GraphSession();

        var warnings = session.Load(doc);

        Assert.Single(warnings);
        Assert.Empty(session.Graph.Nodes);
    }
}
