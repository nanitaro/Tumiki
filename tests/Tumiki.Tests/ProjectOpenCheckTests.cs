// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Text.Json.Nodes;
using Tumiki.Audio.Nodes;
using Tumiki.Audio.Session;
using Tumiki.Core.Project;

namespace Tumiki.Tests;

/// <summary>プロジェクトを開く前の確認 (録音の待機・OSC の公開・ネットワーク上のファイル) と、信頼したファイルの記憶。</summary>
public sealed class ProjectOpenCheckTests : IDisposable
{
    readonly string _folder = Path.Combine(AppContext.BaseDirectory, "ProjectOpenCheckTests-" + Guid.NewGuid().ToString("N"));

    public ProjectOpenCheckTests() => Directory.CreateDirectory(_folder);

    public void Dispose()
    {
        if (Directory.Exists(_folder) && Path.GetFullPath(_folder).StartsWith(AppContext.BaseDirectory, StringComparison.OrdinalIgnoreCase))
            Directory.Delete(_folder, recursive: true);
    }

    static NodeDocument Node(string typeId, string name, JsonObject settings) => new() { Id = Guid.NewGuid(), TypeId = typeId, Name = name, Settings = settings };

    /// <summary>サブグラフの中に、ネットワーク上のファイルを再生するノードを入れたもの (入れ子 2 段)。</summary>
    static NodeDocument NestedSubgraph()
    {
        var inner = new JsonObject
        {
            ["nodes"] = new JsonArray(new JsonObject
            {
                ["id"] = Guid.NewGuid().ToString(), ["typeId"] = FilePlayerNode.TypeId, ["name"] = "奥の再生",
                ["settings"] = new JsonObject { ["path"] = @"\\server\share\deep.wav" },
            }),
        };
        var outer = new JsonObject
        {
            ["nodes"] = new JsonArray(new JsonObject
            {
                ["id"] = Guid.NewGuid().ToString(), ["typeId"] = SubgraphNode.TypeId, ["name"] = "内側", ["settings"] = inner,
            }),
        };
        return Node(SubgraphNode.TypeId, "外側", outer);
    }

    static ProjectDocument Risky()
    {
        var document = new ProjectDocument();
        document.Control.OscEnabled = true;
        document.Control.OscAllowRemote = true;
        document.Nodes.Add(Node(FileRecorderNode.TypeId, "録音", new JsonObject { ["path"] = @"\\attacker\share\mic.wav", ["armed"] = true }));
        document.Nodes.Add(Node(GainNode.TypeId, "ゲイン", new JsonObject { ["gainDb"] = 0.0 }));
        document.Patches.Add(new PatchDocument
        {
            Name = "曲 2",
            Nodes = [Node(MidiFileRecorderNode.TypeId, "MIDI 録音", new JsonObject { ["path"] = @"C:\rec\a.mid", ["armed"] = true }), NestedSubgraph()],
        });
        return document;
    }

    [Theory]
    [InlineData(@"\\server\share\a.wav", true)]
    [InlineData(@"\\?\UNC\server\share\a.wav", true)]
    [InlineData(@"//server/share/a.wav", true)]
    [InlineData(@" ""\\server\share\a.wav"" ", true)]
    // 区切り文字を混ぜた UNC と、NT のパス (Windows が UNC に直す。先頭の \\ と // だけでは見落とした)
    [InlineData(@"\/server/share/a.wav", true)]
    [InlineData(@"/\server\share\a.wav", true)]
    [InlineData(@"\??\UNC\server\share\a.wav", true)]
    [InlineData(@"\\.\pipe\x", true)]
    // URL (Media Foundation が、その先へ接続しに行く)
    [InlineData("http://host/a.mp3", true)]
    [InlineData("HTTPS://host/a.mp3", true)]
    [InlineData("file://server/share/a.wav", true)]
    [InlineData("file:///C:/a.wav", true)]
    // ルート相対とドライブ相対 (ふつうのローカルの絶対パスではない)
    [InlineData(@"\music\a.wav", true)]
    [InlineData("C:a.wav", true)]
    [InlineData(@"C:\music\a.wav", false)]
    [InlineData("C:/music/a.wav", false)]
    [InlineData(@"sub\a.wav", false)]
    [InlineData(@"a.wav", false)]
    [InlineData("", false)]
    public void ネットワークのパスを見分ける(string path, bool expected) => Assert.Equal(expected, ProjectOpenCheck.IsNetworkPath(path));

    [Theory]
    [InlineData("http://host/a.mp3", true)]
    [InlineData(" \"https://host/a.mp3\" ", true)]
    [InlineData("file:///C:/a.wav", true)]
    [InlineData("ms-appdata:///a.wav", true)]
    [InlineData(@"C:\music\a.wav", false)]
    [InlineData("C:a.wav", false)]
    [InlineData(@"\\server\share\a.wav", false)]
    [InlineData(@"sub\a.wav", false)]
    [InlineData("", false)]
    public void URLを見分ける(string path, bool expected) => Assert.Equal(expected, ProjectOpenCheck.IsUrl(path));

    [Fact]
    public void 区切り文字を混ぜたUNCとURLも_見つけて_安全に開く形で印を付ける()
    {
        var document = new ProjectDocument();
        document.Nodes.Add(Node(FilePlayerNode.TypeId, "混ぜた UNC", new JsonObject { ["path"] = @"\/attacker/share/a.wav" }));
        document.Nodes.Add(Node(FilePlayerNode.TypeId, "URL", new JsonObject { ["path"] = "http://127.0.0.1:9/a.mp3" }));
        document.Nodes.Add(Node(MidiFilePlayerNode.TypeId, "NT のパス", new JsonObject { ["path"] = @"\??\UNC\attacker\share\a.mid" }));

        var issues = ProjectOpenCheck.Find(document);
        Assert.Equal(3, issues.Count(i => i.Kind == ProjectOpenIssueKind.NetworkPath));

        ProjectOpenCheck.MakeSafe(document);
        Assert.Empty(ProjectOpenCheck.Find(document));
        Assert.All(document.Nodes, n => Assert.True(n.Settings[ProjectOpenCheck.PathBlockedKey]!.GetValue<bool>()));
    }

    [Fact]
    public void URLのファイル再生は_印がなくても読まず_理由を出す()
    {
        // つながらない先にしておく (読みに行けば、例外か時間切れになり、理由の文言が変わる)
        using var node = new FilePlayerNode(new JsonObject { ["path"] = "http://127.0.0.1:9/a.mp3" });
        Assert.Contains("URL は読み込めません", node.Status);

        // 空のノードに URL を打ったときも、作り直して理由を出す (どちらもファイルなしなので、パスの比べだけでは作り直さない)
        using var empty = new FilePlayerNode(new JsonObject { ["path"] = "" });
        Assert.False(empty.TryApplySettings(new JsonObject { ["path"] = "http://127.0.0.1:9/a.mp3" }));
        using var midi = new MidiFilePlayerNode(new JsonObject { ["path"] = "http://127.0.0.1:9/a.mid" });
        Assert.Contains("URL は読み込めません", midi.Status);
    }

    [Fact]
    public void 録音の待機とOSCの公開とネットワークのパスを_パッチとサブグラフの中まで見つける()
    {
        var issues = ProjectOpenCheck.Find(Risky());

        Assert.Contains(issues, i => i.Kind == ProjectOpenIssueKind.RemoteOsc);
        Assert.Contains(issues, i => i.Kind == ProjectOpenIssueKind.ArmedRecorder && i.NodeName == "録音");
        Assert.Contains(issues, i => i.Kind == ProjectOpenIssueKind.ArmedRecorder && i.NodeName == "MIDI 録音"); // パッチの中
        Assert.Contains(issues, i => i.Kind == ProjectOpenIssueKind.NetworkPath && i.NodeName == "録音");
        Assert.Contains(issues, i => i.Kind == ProjectOpenIssueKind.NetworkPath && i.Detail == @"\\server\share\deep.wav"); // サブグラフの奥
        Assert.Equal(5, issues.Count);
    }

    [Fact]
    public void 何もなければ_項目は空()
    {
        var document = new ProjectDocument();
        document.Control.OscEnabled = true; // このパソコンの中だけなら、知らせない
        document.Nodes.Add(Node(FileRecorderNode.TypeId, "録音", new JsonObject { ["path"] = @"C:\rec\a.wav", ["armed"] = false }));
        document.Nodes.Add(Node(FilePlayerNode.TypeId, "再生", new JsonObject { ["path"] = @"C:\music\a.wav" }));

        Assert.Empty(ProjectOpenCheck.Find(document));
    }

    [Fact]
    public void 安全に開く形では_待機を解き_OSCをこのパソコンの中だけにし_ネットワークのパスに印を付ける()
    {
        var document = Risky();

        ProjectOpenCheck.MakeSafe(document);

        Assert.Empty(ProjectOpenCheck.Find(document));
        Assert.False(document.Control.OscAllowRemote);
        Assert.True(document.Control.OscEnabled); // OSC そのものは止めない
        var recorder = document.Nodes[0].Settings;
        Assert.False(recorder["armed"]!.GetValue<bool>());
        Assert.Equal(@"\\attacker\share\mic.wav", recorder["path"]!.GetValue<string>()); // パスは残す
        Assert.True(recorder[ProjectOpenCheck.PathBlockedKey]!.GetValue<bool>());
        Assert.False(document.Patches[0].Nodes[0].Settings["armed"]!.GetValue<bool>());
        Assert.Null(document.Patches[0].Nodes[0].Settings[ProjectOpenCheck.PathBlockedKey]); // ローカルのパスには付けない
        var deep = ProjectOpenCheck.EnumerateNodes(document).Single(n => n.Name == "奥の再生").Settings;
        Assert.True(deep[ProjectOpenCheck.PathBlockedKey]!.GetValue<bool>());

        // 保存して読み戻しても、印は残る (書き換えたのは、ドキュメントの中の設定そのもの)
        var reread = ProjectDocument.FromJson(document.ToJson());
        Assert.Empty(ProjectOpenCheck.Find(reread));
    }

    [Fact]
    public void 印の付いたファイル再生は_ファイルを読まず_理由を出し_選び直すと読む()
    {
        var wav = Path.Combine(_folder, "a.wav");
        using (var writer = new NAudio.Wave.WaveFileWriter(wav, NAudio.Wave.WaveFormat.CreateIeeeFloatWaveFormat(48000, 2))) writer.WriteSamples(new float[960], 0, 960);
        var settings = new JsonObject { ["path"] = wav, [ProjectOpenCheck.PathBlockedKey] = true };

        using var node = new FilePlayerNode(settings);
        Assert.Contains("ネットワーク上のファイル", node.Status);

        // 設定欄で選び直すと、印が消え、ファイルが変わったとみなして作り直しになる
        var chosen = (JsonObject)settings.DeepClone();
        ProjectOpenCheck.SetPath(chosen, wav);
        Assert.Null(chosen[ProjectOpenCheck.PathBlockedKey]);
        Assert.False(node.TryApplySettings(chosen));
    }

    [Fact]
    public void 印の付いたサウンドフォントは_読まずに理由を出す()
    {
        using var node = new SoundFontNode(new JsonObject { ["path"] = @"\\server\share\a.sf2", [ProjectOpenCheck.PathBlockedKey] = true });
        Assert.Equal(FileNodeSettingsMessage, node.Error);
    }

    const string FileNodeSettingsMessage = "ネットワーク上のファイルのため、読んでいません。ファイルを選び直してください";

    // ---- 信頼したファイルの記憶 ----

    [Fact]
    public void 信頼の記憶は_パスと中身が同じときだけ_信頼する()
    {
        var store = new TrustedProjectStore(Path.Combine(_folder, "trustedprojects.json"));
        var path = Path.Combine(_folder, "song.tumiki");
        var hash = TrustedProjectStore.Hash("abc"u8);

        store.Trust(path, hash);

        var reloaded = new TrustedProjectStore(Path.Combine(_folder, "trustedprojects.json"));
        Assert.True(reloaded.IsTrusted(path.ToUpperInvariant(), hash));
        Assert.False(reloaded.IsTrusted(path, TrustedProjectStore.Hash("abd"u8))); // 中身が変わった
        Assert.False(reloaded.IsTrusted(Path.Combine(_folder, "other.tumiki"), hash)); // 別のファイル
    }

    [Fact]
    public void 信頼の記憶は_上限を超えると古いものから忘れる()
    {
        var store = new TrustedProjectStore(Path.Combine(_folder, "trustedprojects.json"));
        for (int i = 0; i <= TrustedProjectStore.MaxEntries; i++) store.Trust(Path.Combine(_folder, $"{i}.tumiki"), "h");

        Assert.False(store.IsTrusted(Path.Combine(_folder, "0.tumiki"), "h"));
        Assert.True(store.IsTrusted(Path.Combine(_folder, $"{TrustedProjectStore.MaxEntries}.tumiki"), "h"));
    }

    [Fact]
    public void 自分で保存したファイルは尋ねず_ほかで書き換えられるとまた尋ねる()
    {
        using var session = new GraphSession();
        var workspace = new ProjectWorkspace(session, Path.Combine(_folder, "UserData"));
        session.AddNode(FileRecorderNode.TypeId, 0, 0, new JsonObject { ["path"] = @"C:\rec\a.wav", ["armed"] = true });
        var path = Path.Combine(_folder, "song.tumiki");

        workspace.SaveTo(path);
        var document = workspace.ReadFile(path, out var hash);
        Assert.Empty(workspace.FindOpenIssues(path, hash, document));

        // 他人が中身を書き換えた (同じ名前で置き換えた)
        File.WriteAllText(path, document.ToJson() + " ");
        var changed = workspace.ReadFile(path, out var changedHash);
        Assert.NotEqual(hash, changedHash);
        Assert.Contains(workspace.FindOpenIssues(path, changedHash, changed), i => i.Kind == ProjectOpenIssueKind.ArmedRecorder);
    }

    [Fact]
    public void BOM付きのファイルも読める()
    {
        using var session = new GraphSession();
        var workspace = new ProjectWorkspace(session, Path.Combine(_folder, "UserData"));
        var path = Path.Combine(_folder, "bom.tumiki");
        File.WriteAllText(path, new ProjectDocument().ToJson(), new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: true));

        var document = workspace.ReadFile(path, out var hash);

        Assert.NotNull(document);
        Assert.Equal(TrustedProjectStore.Hash(File.ReadAllBytes(path)), hash);
    }
}
