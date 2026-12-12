// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Text.Json.Nodes;
using Tumiki.Audio.Nodes;
using Tumiki.Audio.Session;
using Tumiki.Core.Devices;

namespace Tumiki.Tests;

/// <summary>MIDI 入力ノードの「タイミング」(安定 / 低遅延) の設定と、デバイスの要件。</summary>
public class MidiInputTimingTests
{
    static readonly MidiDeviceRef Keyboard = new(MidiApi.WinMM, "kbd", "Keyboard");

    static JsonObject Settings(MidiDeviceRef device, string? timing)
    {
        var settings = new JsonObject();
        NodeSettings.Set(settings, "device", device);
        if (timing != null) settings["timing"] = timing;
        return settings;
    }

    [Fact]
    public void 項目のない古い設定は安定で_低遅延の要件に入らない()
    {
        var node = new MidiInputNode(Settings(Keyboard, null));
        Assert.False(node.LowLatency);
        var requirements = new Tumiki.Audio.Devices.DeviceRequirements();
        node.CollectRequirements(requirements);
        Assert.Contains(Keyboard, requirements.MidiInputs);
        Assert.Empty(requirements.LowLatencyMidiInputs);
    }

    [Fact]
    public void 低遅延の設定はデバイスを低遅延の要件にも入れる()
    {
        var node = new MidiInputNode(Settings(Keyboard, MidiInputNode.TimingLowLatency));
        Assert.True(node.LowLatency);
        var requirements = new Tumiki.Audio.Devices.DeviceRequirements();
        node.CollectRequirements(requirements);
        Assert.Contains(Keyboard, requirements.MidiInputs);
        Assert.Contains(Keyboard, requirements.LowLatencyMidiInputs);
    }

    [Fact]
    public void 同じデバイスを安定と低遅延のノードで使うと低遅延になる()
    {
        using var session = new GraphSession();
        session.AddNode(MidiInputNode.TypeId, 0, 0, Settings(Keyboard, MidiInputNode.TimingStable));
        // 名前が違っても、API と ID が同じなら同じデバイス
        session.AddNode(MidiInputNode.TypeId, 0, 100, Settings(Keyboard with { Name = "別名" }, MidiInputNode.TimingLowLatency));
        var requirements = session.CollectRequirements();
        Assert.Single(requirements.MidiInputs);
        Assert.Single(requirements.LowLatencyMidiInputs);
    }
}
