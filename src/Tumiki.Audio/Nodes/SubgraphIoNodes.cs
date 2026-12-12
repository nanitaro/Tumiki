// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using Tumiki.Audio.Engine;
using Tumiki.Core.Graph;

namespace Tumiki.Audio.Nodes;

/// <summary>サブグラフの中で、外から入ってくる音と MIDI を出すノード。</summary>
sealed class SubgraphInputNode(IReadOnlyList<SubgraphPort> inputs) : IAudioNode
{
    public IReadOnlyList<PortInfo> Ports { get; } = [.. inputs.Select(p => p.Kind == PortKind.Audio ? PortInfo.AudioOut(p.Id, p.Name) : PortInfo.MidiOut(p.Id, p.Name))];

    /// <summary>外側 (サブグラフのノード) の、いま処理しているブロック。</summary>
    public ProcessContext? Source { get; set; }

    public void Prepare(EngineFormat format) { }

    public void Process(ProcessContext context)
    {
        if (Source is not { } source) return;
        int audio = 0, midi = 0;
        foreach (var port in inputs)
        {
            if (port.Kind == PortKind.Audio)
            {
                source.Input(audio).CopyTo(context.Output(audio));
                audio++;
            }
            else
            {
                context.MidiOutputs[midi].AddRange(source.MidiInputs[midi]);
                midi++;
            }
        }
    }

    public void Dispose() { }
}

/// <summary>サブグラフの中で、外へ出ていく音と MIDI を受けるノード。</summary>
sealed class SubgraphOutputNode(IReadOnlyList<SubgraphPort> outputs) : IAudioNode
{
    public IReadOnlyList<PortInfo> Ports { get; } = [.. outputs.Select(p => p.Kind == PortKind.Audio ? PortInfo.AudioIn(p.Id, p.Name) : PortInfo.MidiIn(p.Id, p.Name))];

    /// <summary>外側 (サブグラフのノード) の、いま処理しているブロック。</summary>
    public ProcessContext? Target { get; set; }

    public void Prepare(EngineFormat format) { }

    public void Process(ProcessContext context)
    {
        if (Target is not { } target) return;
        int audio = 0, midi = 0;
        foreach (var port in outputs)
        {
            if (port.Kind == PortKind.Audio)
            {
                context.Input(audio).CopyTo(target.Output(audio));
                audio++;
            }
            else
            {
                target.MidiOutputs[midi].AddRange(context.MidiInputs[midi]);
                midi++;
            }
        }
    }

    public void Dispose() { }
}
