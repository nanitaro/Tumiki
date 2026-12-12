// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using Tumiki.Core.Graph;

namespace Tumiki.Tests;

public class GraphModelTests
{
    static NodeModel AddNode(GraphModel graph, params PortInfo[] ports)
    {
        var node = new NodeModel(Guid.NewGuid(), "test", "test");
        graph.AddNode(node);
        graph.SetPorts(node.Id, ports);
        return node;
    }

    [Fact]
    public void 出力から入力へつなげる()
    {
        var g = new GraphModel();
        var a = AddNode(g, PortInfo.AudioOut("o", "o"));
        var b = AddNode(g, PortInfo.AudioIn("i", "i"));
        var c = new ConnectionModel(a.Id, "o", b.Id, "i");

        Assert.Equal(ConnectionCheck.Ok, g.CanConnect(c));
        g.Connect(c);
        Assert.Equal(ConnectionCheck.AlreadyConnected, g.CanConnect(c));
    }

    [Fact]
    public void 種類や向きが合わない接続は拒否する()
    {
        var g = new GraphModel();
        var a = AddNode(g, PortInfo.AudioOut("o", "o"), PortInfo.AudioIn("i", "i"));
        var b = AddNode(g, PortInfo.MidiIn("m", "m"), PortInfo.AudioIn("i", "i"));

        Assert.Equal(ConnectionCheck.KindMismatch, g.CanConnect(new(a.Id, "o", b.Id, "m")));
        Assert.Equal(ConnectionCheck.DirectionMismatch, g.CanConnect(new(a.Id, "i", b.Id, "i")));
        Assert.Equal(ConnectionCheck.PortNotFound, g.CanConnect(new(a.Id, "x", b.Id, "i")));
        Assert.Equal(ConnectionCheck.NodeNotFound, g.CanConnect(new(Guid.NewGuid(), "o", b.Id, "i")));
    }

    [Fact]
    public void ループになる接続は拒否する()
    {
        var g = new GraphModel();
        var ports = new[] { PortInfo.AudioIn("i", "i"), PortInfo.AudioOut("o", "o") };
        var a = AddNode(g, ports);
        var b = AddNode(g, ports);
        var c = AddNode(g, ports);
        g.Connect(new(a.Id, "o", b.Id, "i"));
        g.Connect(new(b.Id, "o", c.Id, "i"));

        Assert.Equal(ConnectionCheck.WouldCreateCycle, g.CanConnect(new(c.Id, "o", a.Id, "i")));
        Assert.Equal(ConnectionCheck.WouldCreateCycle, g.CanConnect(new(a.Id, "o", a.Id, "i")));
    }

    [Fact]
    public void ノードを消すとつながる接続も消える()
    {
        var g = new GraphModel();
        var a = AddNode(g, PortInfo.AudioOut("o", "o"));
        var b = AddNode(g, PortInfo.AudioIn("i", "i"), PortInfo.AudioOut("o", "o"));
        var c = AddNode(g, PortInfo.AudioIn("i", "i"));
        g.Connect(new(a.Id, "o", b.Id, "i"));
        g.Connect(new(b.Id, "o", c.Id, "i"));

        var removed = g.RemoveNode(b.Id);

        Assert.Equal(2, removed.Count);
        Assert.Empty(g.Connections);
        Assert.Equal(2, g.Nodes.Count);
    }

    [Fact]
    public void ポートが変わると合わなくなった接続が外れる()
    {
        var g = new GraphModel();
        var a = AddNode(g, PortInfo.AudioOut("o1", "1"), PortInfo.AudioOut("o2", "2"));
        var b = AddNode(g, PortInfo.AudioIn("i1", "1"), PortInfo.AudioIn("i2", "2"));
        g.Connect(new(a.Id, "o1", b.Id, "i1"));
        g.Connect(new(a.Id, "o2", b.Id, "i2"));

        // b の入力を 1 チャンネルに減らす
        var removed = g.SetPorts(b.Id, [PortInfo.AudioIn("i1", "1")]);

        Assert.Single(removed);
        Assert.Equal("i2", removed[0].TargetPortId);
        Assert.Single(g.Connections);
    }

    [Fact]
    public void 処理順は接続の向きに従う()
    {
        var g = new GraphModel();
        var ports = new[] { PortInfo.AudioIn("i", "i"), PortInfo.AudioOut("o", "o") };
        var c = AddNode(g, ports);
        var b = AddNode(g, ports);
        var a = AddNode(g, ports);
        g.Connect(new(a.Id, "o", b.Id, "i"));
        g.Connect(new(b.Id, "o", c.Id, "i"));

        var order = GraphTopology.Sort(g).Select(n => n.Id).ToList();

        Assert.True(order.IndexOf(a.Id) < order.IndexOf(b.Id));
        Assert.True(order.IndexOf(b.Id) < order.IndexOf(c.Id));
    }
}
