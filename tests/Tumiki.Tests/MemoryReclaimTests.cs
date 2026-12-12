// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using Tumiki.Audio.Engine;
using Tumiki.Audio.Nodes;
using Tumiki.Audio.Session;
using Tumiki.Core.Graph;

namespace Tumiki.Tests;

/// <summary>
/// 大きなノードを捨てたあと、メモリを OS へ返す仕組み。捨てた配列は回収されても、ランタイムは OS へすぐ返さない
/// (普通の強制 GC では数秒かかる)。Aggressive の GC をかけると、その場で返る。
/// </summary>
public sealed class MemoryReclaimTests
{
    sealed class LargeNode : ILargeMemoryNode
    {
        public IReadOnlyList<PortInfo> Ports => [];
        public void Prepare(EngineFormat format) { }
        public void Process(ProcessContext context) { }
        public void Dispose() { }
    }

    sealed class SmallNode : IAudioNode
    {
        public IReadOnlyList<PortInfo> Ports => [];
        public void Prepare(EngineFormat format) { }
        public void Process(ProcessContext context) { }
        public void Dispose() { }
    }

    [Fact]
    public void 大きなノードを破棄したときだけ要求が立つ()
    {
        var engine = new AudioEngine();
        engine.Retire(new SmallNode());
        Assert.False(engine.IsMemoryReclaimRequested);
        engine.Retire(new LargeNode()); // 停止中は、その場で破棄される
        Assert.True(engine.IsMemoryReclaimRequested);
    }

    [Fact]
    public void 動作中は要求を残し_止まってから返す()
    {
        var engine = new AudioEngine();
        engine.Retire(new LargeNode());
        engine.IsRunning = true;
        engine.ReclaimMemoryIfRequested();
        Assert.True(engine.IsMemoryReclaimRequested); // 動作中は GC を呼ばない (音が途切れるため)

        engine.IsRunning = false;
        var before = GC.CollectionCount(2);
        engine.ReclaimMemoryIfRequested();
        Assert.False(engine.IsMemoryReclaimRequested);
        Assert.True(GC.CollectionCount(2) > before);
    }

    [Fact]
    public void 動作中に捨てたノードは_ブロックが進んで破棄されたあとに要求が立つ()
    {
        var engine = new AudioEngine();
        engine.IsRunning = true;
        engine.Retire(new LargeNode());
        engine.CollectRetired();
        Assert.False(engine.IsMemoryReclaimRequested); // まだ破棄されていない
        for (int i = 0; i < 3; i++) engine.ProcessBlock(480, 48000);
        engine.CollectRetired();
        Assert.True(engine.IsMemoryReclaimRequested);
    }

    [Fact]
    public void ノードの削除のあと_Tickで返す()
    {
        using var session = new GraphSession();
        var model = session.AddNode(DelayNode.TypeId, 0, 0);
        session.RemoveNode(model.Id);
        Assert.True(session.Engine.IsMemoryReclaimRequested);
        var before = GC.CollectionCount(2);
        session.Tick();
        Assert.False(session.Engine.IsMemoryReclaimRequested);
        Assert.True(GC.CollectionCount(2) > before);
    }

    [Fact]
    public void 新規作成と開くでは_要求がなくても返す()
    {
        using var session = new GraphSession();
        var before = GC.CollectionCount(2);
        session.New();
        Assert.True(GC.CollectionCount(2) > before);

        before = GC.CollectionCount(2);
        session.Load(session.Save());
        Assert.True(GC.CollectionCount(2) > before);
    }
}
