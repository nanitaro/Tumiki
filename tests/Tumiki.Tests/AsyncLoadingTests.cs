// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Collections.Concurrent;
using Tumiki.Audio.Nodes;
using Tumiki.Audio.Session;
using Tumiki.Core.Graph;
using Tumiki.Core.Plugins;
using Tumiki.Plugins;

namespace Tumiki.Tests;

/// <summary>プラグインを別のスレッドで読み込むときの、仮のノードと入れ替え。実際のプラグインが入っていない環境では飛ばす。</summary>
[Collection("Plugins")]
public class AsyncLoadingTests
{
    static string NovaPath => TestPlugins.Path("TdrNova.Vst3");

    static AsyncLoadingTests() => PluginNodes.Register();

    /// <summary>画面スレッドの代わり: Post されたものを、テストが Pump したときに実行する。</summary>
    sealed class PumpContext : SynchronizationContext
    {
        readonly BlockingCollection<(SendOrPostCallback, object?)> _queue = [];

        public override void Post(SendOrPostCallback d, object? state) => _queue.Add((d, state));

        public bool Pump(Func<bool> done, int timeoutMs = 60000)
        {
            var end = Environment.TickCount64 + timeoutMs;
            while (!done() && Environment.TickCount64 < end)
            {
                if (_queue.TryTake(out var item, 50)) item.Item1(item.Item2);
            }
            return done();
        }
    }

    static GraphSession NewSession(PumpContext context)
    {
        SynchronizationContext.SetSynchronizationContext(context);
        return new GraphSession { AsyncLoading = true };
    }

    static System.Text.Json.Nodes.JsonObject Settings() =>
        PluginNodes.CreateSettings(new PluginInfo(NovaPath, "", "TDR Nova", "", "Fx|EQ", PluginKind.Effect, 64));

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void 保存されたバイパスは仮の端子では変更せず_読み込み完了後に判定する(bool outputOnly)
    {
        var typeId = $"test.bypass-loading.{outputOnly}";
        NodeRegistry.Register(new NodeTypeInfo(typeId, "判定用", "テスト",
            s => outputOnly ? new TestToneNode(s) : new GainNode(s),
            // 一覧には出さない (出すと、同時に走るノード一覧のテストが、別名や分類の無い種類として拾って失敗する)
            InPalette: false, PendingPorts: _ => [], CreateOnUiThread: _ => true));
        var previous = SynchronizationContext.Current;
        try
        {
            var context = new PumpContext();
            using var session = NewSession(context);
            var model = session.AddNode(new Tumiki.Core.Project.NodeDocument
            {
                Id = Guid.NewGuid(), TypeId = typeId, Mode = NodeMode.Bypass,
            });
            Assert.False(model.CanBypass);
            Assert.Equal(NodeMode.Bypass, model.Mode);
            Tumiki.Audio.Engine.RenderPlan.Build(session.Graph,
                new Dictionary<Guid, Tumiki.Audio.Engine.IAudioNode> { [model.Id] = session.GetNode(model.Id)! },
                new Tumiki.Audio.Engine.EngineFormat(48000, 64));
            Assert.Equal(NodeMode.Bypass, model.Mode);
            Assert.True(context.Pump(() => session.LoadingCount == 0));
            Assert.Equal(!outputOnly, model.CanBypass);
            Assert.Equal(outputOnly ? NodeMode.Mute : NodeMode.Bypass, model.Mode);
        }
        finally { SynchronizationContext.SetSynchronizationContext(previous); }
    }

    [Fact]
    public void 読み込み中は仮のノードがあり_終わると本物に入れ替わって_接続が残る()
    {
        Assert.SkipUnless((File.Exists(NovaPath) || Directory.Exists(NovaPath)), "TDR Nova がインストールされていません");
        var context = new PumpContext();
        using var session = NewSession(context);
        var loaded = new List<NodeLoadedEventArgs>();
        session.NodeLoaded += (_, e) => loaded.Add(e);

        var tone = session.AddNode(TestToneNode.TypeId, 0, 0);
        var plugin = session.AddNode(Vst3Node.TypeId, 200, 0, Settings(), "TDR Nova");
        Assert.IsType<PendingNode>(session.GetNode(plugin.Id));
        Assert.Equal(1, session.LoadingCount);
        // 仮のノードにも、標準のポートがあって、読み込み中につないでおける
        Assert.Equal(ConnectionCheck.Ok, session.Connect(new(tone.Id, "out1", plugin.Id, "in1")));

        Assert.True(context.Pump(() => loaded.Count > 0));
        var node = Assert.IsType<Vst3Node>(session.GetNode(plugin.Id));
        Assert.Null(node.Error);
        Assert.Equal(0, session.LoadingCount);
        Assert.Single(session.Graph.Connections);
    }

    [Fact]
    public void 読み込み中にノードを消しても_落ちず_できたノードは捨てる()
    {
        Assert.SkipUnless((File.Exists(NovaPath) || Directory.Exists(NovaPath)), "TDR Nova がインストールされていません");
        var context = new PumpContext();
        using var session = NewSession(context);

        var plugin = session.AddNode(Vst3Node.TypeId, 0, 0, Settings(), "TDR Nova");
        session.RemoveNode(plugin.Id);

        Assert.True(context.Pump(() => session.LoadingCount == 0));
        Assert.Null(session.GetNode(plugin.Id));
        Assert.Empty(session.Graph.Nodes);
    }

    /// <summary>作ったスレッドを覚える、テスト専用のノードの種類を登録する。中身はゲインのノード。</summary>
    static string RegisterThreadProbe(string typeId, bool onUiThread, List<int> createdOn)
    {
        NodeRegistry.Register(new NodeTypeInfo(typeId, "スレッドの確認", "テスト", s =>
        {
            lock (createdOn) createdOn.Add(Environment.CurrentManagedThreadId);
            return new GainNode(s);
        }, InPalette: false, PendingPorts: _ => [PortInfo.AudioIn("in1", "1"), PortInfo.AudioOut("out1", "1")], CreateOnUiThread: _ => onUiThread));
        return typeId;
    }

    [Fact]
    public void 画面スレッドで作る種類は_仮のノードを置いたあと_画面スレッドで作る()
    {
        var createdOn = new List<int>();
        var typeId = RegisterThreadProbe("test.thread-probe.ui", onUiThread: true, createdOn);
        var context = new PumpContext();
        using var session = NewSession(context);

        var model = session.AddNode(typeId, 0, 0);
        // 足した時点では、まだ作らない (仮のノードを描いてから作る)
        Assert.IsType<PendingNode>(session.GetNode(model.Id));
        Assert.Empty(createdOn);

        Assert.True(context.Pump(() => session.LoadingCount == 0));
        Assert.IsType<GainNode>(session.GetNode(model.Id));
        Assert.Equal([Environment.CurrentManagedThreadId], createdOn);
    }

    [Fact]
    public void 画面スレッドで作らない種類は_別のスレッドで作る()
    {
        var createdOn = new List<int>();
        var typeId = RegisterThreadProbe("test.thread-probe.worker", onUiThread: false, createdOn);
        var context = new PumpContext();
        using var session = NewSession(context);

        var model = session.AddNode(typeId, 0, 0);
        Assert.True(context.Pump(() => session.LoadingCount == 0));
        Assert.IsType<GainNode>(session.GetNode(model.Id));
        var thread = Assert.Single(createdOn);
        Assert.NotEqual(Environment.CurrentManagedThreadId, thread);
    }

    [Fact]
    public void 本体の中で動くプラグインだけを_画面スレッドで作る()
    {
        var vst3 = NodeRegistry.Find(Vst3Node.TypeId)!;
        var settings = Settings();
        Assert.True(vst3.CreateOnUiThread!(settings));
        settings["bridge"] = true;
        Assert.False(vst3.CreateOnUiThread!(settings));
    }

    [Fact]
    public void 読み込めないプラグインは_仮のノードのまま残り_理由が記録される()
    {
        var context = new PumpContext();
        using var session = NewSession(context);
        var settings = Settings();
        settings["path"] = @"C:\存在しない\Missing.vst3";

        var plugin = session.AddNode(Vst3Node.TypeId, 0, 0, settings, "Missing");
        Assert.True(context.Pump(() => session.LoadingCount == 0));
        // 読み込めなかったプラグインのノードは、エラーを持った本物のノードになる (Vst3Node は例外ではなく Error で知らせる)
        var node = session.GetNode(plugin.Id);
        Assert.True(node is IPluginNode { Error: not null } or PendingNode { Error: not null });
    }
}
