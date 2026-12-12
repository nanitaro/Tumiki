// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Numerics.Tensors;
using System.Text.Json.Nodes;
using Tumiki.Audio.Devices;
using Tumiki.Audio.Engine;
using Tumiki.Core.Devices;
using Tumiki.Core.Graph;

namespace Tumiki.Audio.Nodes;

/// <summary>
/// オーディオ出力ノード。入力ポート i をデバイスのチャンネル firstChannel + i に足し込む。
/// device が未設定ならマスターデバイスに出す。
/// </summary>
public sealed class AudioOutputNode : IAudioNode, IDeviceNode
{
    public const string TypeId = "audio.output";

    readonly AudioDeviceRef? _device;
    readonly int _firstChannel;
    OutputBus? _bus;

    public AudioOutputNode(JsonObject settings)
    {
        _device = NodeSettings.GetAudioDevice(settings);
        var channels = Math.Clamp(NodeSettings.GetInt(settings, "channels", 2), 1, 32);
        _firstChannel = Math.Max(0, NodeSettings.GetInt(settings, "firstChannel", 0));
        Ports = Enumerable.Range(0, channels).Select(i => PortInfo.AudioIn($"in{i + 1}", $"{_firstChannel + i + 1}")).ToList();
    }

    public IReadOnlyList<PortInfo> Ports { get; }

    public void CollectRequirements(DeviceRequirements requirements)
    {
        if (_device != null) requirements.AudioOutputs.Add(_device);
    }

    public void AttachDevices(DeviceSet? devices) =>
        Volatile.Write(ref _bus, devices == null ? null : devices.GetOutputBus(_device ?? devices.MasterRef));

    public void Prepare(EngineFormat format) { }

    public void Process(ProcessContext context)
    {
        var bus = Volatile.Read(ref _bus);
        if (bus == null) return;
        for (int i = 0; i < context.AudioInputs.Length; i++)
        {
            var ch = _firstChannel + i;
            if (ch >= bus.Channels) break;
            var dst = bus.Block[ch].AsSpan(0, context.Frames);
            TensorPrimitives.Add(dst, context.Input(i), dst);
        }
    }

    public void Dispose() { }
}

/// <summary>
/// オーディオ入力ノード。デバイスのチャンネル firstChannel + i を出力ポート i に出す。
/// useMaster が true なら「マスター入力」で、マスターデバイスが ASIO のときだけ、その入力を使う (device は使わない)。
/// </summary>
public sealed class AudioInputNode : IAudioNode, IDeviceNode
{
    public const string TypeId = "audio.input";

    readonly AudioDeviceRef? _device;
    readonly int _firstChannel;
    InputBus? _bus;

    /// <summary>設定が「マスター入力」か。device が null の入力ノードは「なし」の意味なので、別の項目で持つ。</summary>
    public static bool IsMasterInput(JsonObject settings) => NodeSettings.GetBool(settings, "useMaster", false);

    public AudioInputNode(JsonObject settings)
    {
        UsesMasterInput = IsMasterInput(settings);
        _device = UsesMasterInput ? null : NodeSettings.GetAudioDevice(settings);
        var channels = Math.Clamp(NodeSettings.GetInt(settings, "channels", 2), 1, 32);
        _firstChannel = Math.Max(0, NodeSettings.GetInt(settings, "firstChannel", 0));
        Ports = Enumerable.Range(0, channels).Select(i => PortInfo.AudioOut($"out{i + 1}", $"{_firstChannel + i + 1}")).ToList();
    }

    public IReadOnlyList<PortInfo> Ports { get; }

    /// <summary>「マスター入力」か。必要なデバイスには、セッションがマスターを足す (ノードはマスターを知らないため)。</summary>
    public bool UsesMasterInput { get; }

    public void CollectRequirements(DeviceRequirements requirements)
    {
        if (_device != null) requirements.AudioInputs.Add(_device);
    }

    public void AttachDevices(DeviceSet? devices) =>
        Volatile.Write(ref _bus, devices == null ? null : SourceDevice(devices) is { } device ? devices.GetInputBus(device) : null);

    // マスター入力は、マスターが ASIO のときだけ (ほかの API は、入力と出力が別のデバイスなので、マスターの入力はない)
    AudioDeviceRef? SourceDevice(DeviceSet devices) =>
        !UsesMasterInput ? _device : devices.MasterRef.Api == AudioApi.Asio ? devices.MasterRef : null;

    public void Prepare(EngineFormat format) { }

    public void Process(ProcessContext context)
    {
        var bus = Volatile.Read(ref _bus);
        if (bus == null) return;
        for (int i = 0; i < context.AudioOutputs.Length; i++)
        {
            var ch = _firstChannel + i;
            if (ch >= bus.Channels) break;
            bus.Block[ch].AsSpan(0, context.Frames).CopyTo(context.Output(i));
        }
    }

    public void Dispose() { }
}

/// <summary>MIDI 入力ノード。channel が 1〜16 なら、そのチャンネルのメッセージだけを通す (0 はすべて)。</summary>
public sealed class MidiInputNode : IAudioNode, IDeviceNode
{
    public const string TypeId = "midi.input";

    readonly MidiDeviceRef? _device;
    readonly int _channel;
    MidiBuffer? _source;

    /// <summary>設定 "timing" の値。安定 (既定。揺らぎを抑える) と、低遅延 (ブロックの先頭に置く)。</summary>
    public const string TimingStable = "stable";
    public const string TimingLowLatency = "lowLatency";

    public MidiInputNode(JsonObject settings)
    {
        _device = NodeSettings.GetMidiDevice(settings);
        _channel = Math.Clamp(NodeSettings.GetInt(settings, "channel", 0), 0, 16);
        LowLatency = IsLowLatency(settings);
    }

    /// <summary>低遅延で受けるか。項目のない古い設定は安定。</summary>
    public bool LowLatency { get; }

    public static bool IsLowLatency(JsonObject settings) => NodeSettings.Get<string>(settings, "timing") == TimingLowLatency;

    public IReadOnlyList<PortInfo> Ports { get; } = [PortInfo.MidiOut("out", "MIDI")];

    public void CollectRequirements(DeviceRequirements requirements)
    {
        if (_device == null) return;
        requirements.MidiInputs.Add(_device);
        if (LowLatency) requirements.LowLatencyMidiInputs.Add(_device);
    }

    public void AttachDevices(DeviceSet? devices) =>
        Volatile.Write(ref _source, devices == null || _device == null ? null : devices.GetMidiInput(_device));

    public void Prepare(EngineFormat format) { }

    public void Process(ProcessContext context)
    {
        var source = Volatile.Read(ref _source);
        if (source == null) return;
        var output = context.MidiOutputs[0];
        foreach (ref readonly var m in source.Messages)
        {
            if (_channel != 0 && m.IsChannelMessage && m.Channel != _channel - 1) continue;
            output.AddFrom(source, m);
        }
    }

    public void Dispose() { }
}

/// <summary>MIDI 出力ノード。入力されたメッセージをデバイスへ送る。</summary>
public sealed class MidiOutputNode : IAudioNode, IDeviceNode
{
    public const string TypeId = "midi.output";

    readonly MidiDeviceRef? _device;
    MidiOutputDevice? _target;

    public MidiOutputNode(JsonObject settings) => _device = NodeSettings.GetMidiDevice(settings);

    public IReadOnlyList<PortInfo> Ports { get; } = [PortInfo.MidiIn("in", "MIDI")];

    public void CollectRequirements(DeviceRequirements requirements)
    {
        if (_device != null) requirements.MidiOutputs.Add(_device);
    }

    public void AttachDevices(DeviceSet? devices) =>
        AttachOutput(devices == null || _device == null ? null : devices.GetMidiOutputDevice(_device));

    internal void AttachOutput(MidiOutputDevice? output) => Volatile.Write(ref _target, output);

    // 全体のパニックは DeviceSet が処理する。ここではミュートした出力だけを止める。
    internal void Silence() => Volatile.Read(ref _target)?.RequestPanic();

    public void Prepare(EngineFormat format) { }

    public void Process(ProcessContext context) => Volatile.Read(ref _target)?.Block.AddRange(context.MidiInputs[0]);

    public void Dispose() { }
}
