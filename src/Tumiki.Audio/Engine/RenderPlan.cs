// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Numerics.Tensors;
using Tumiki.Core.Graph;

namespace Tumiki.Audio.Engine;

/// <summary>
/// オーディオスレッドが実行する処理手順。グラフが変わるたびに画面スレッドで作り直し、エンジンで差し替える。
/// ノードはトポロジカル順に並び、各ノードの入力は接続元の出力を足し合わせて作る。
/// </summary>
public sealed class RenderPlan
{
    readonly Step[] _steps;

    internal RenderPlan(Step[] steps, EngineFormat format)
    {
        _steps = steps;
        Format = format;
    }

    public EngineFormat Format { get; }

    public int StepCount => _steps.Length;

    /// <summary>直近に Process で例外を出したノード (診断用)。</summary>
    public Guid? FailedNodeId { get; private set; }

    public string? FailureMessage { get; private set; }

    public static RenderPlan Build(GraphModel graph, IReadOnlyDictionary<Guid, IAudioNode> nodes, EngineFormat format) =>
        RenderPlanBuilder.Build(graph, nodes, format);

    /// <summary>バイパス / ミュートを切り替えるときのフェードの長さ (秒)。急に切り替えると、プチッという音が出るため。</summary>
    public const double FadeSeconds = 0.01;

    /// <summary>フェードの長さ (サンプル数)。</summary>
    public int FadeFrames { get; internal init; }

    /// <summary>モードごとの、処理した音と入力をそのまま渡す音の重み。</summary>
    internal static (float Processed, float Dry) Weights(NodeMode mode) => mode switch
    {
        NodeMode.Bypass => (0f, 1f),
        NodeMode.Mute => (0f, 0f),
        _ => (1f, 0f),
    };

    /// <summary>グラフ全体で一番長い遅延 (サンプル数)。</summary>
    public int MaxLatencySamples { get; internal init; }

    /// <summary>1 ブロックを処理する (オーディオスレッド)。</summary>
    public void Process(int frames) => Process(frames, TransportState.Default);

    /// <summary>1 ブロックを処理する (オーディオスレッド)。transport はブロックの先頭の、テンポと再生の状態。</summary>
    public void Process(int frames, in TransportState transport)
    {
        foreach (var step in _steps)
        {
            var ctx = step.Context;
            ctx.Frames = frames;
            ctx.Transport = transport;

            for (int i = 0; i < step.AudioSources.Length; i++)
            {
                var dst = ctx.AudioInputs[i].AsSpan(0, frames);
                var sources = step.AudioSources[i];
                if (sources.Length == 0)
                {
                    dst.Clear();
                    continue;
                }
                var delays = step.AudioDelays[i];
                for (int s = 0; s < sources.Length; s++)
                {
                    var source = sources[s].AsSpan(0, frames);
                    if (delays[s] is { } delay)
                    {
                        var delayed = step.Scratch.AsSpan(0, frames);
                        delay.Process(source, delayed);
                        source = delayed;
                    }
                    if (s == 0) source.CopyTo(dst);
                    else TensorPrimitives.Add(dst, source, dst);
                }
            }

            for (int i = 0; i < step.MidiSources.Length; i++)
            {
                var dst = ctx.MidiInputs[i];
                dst.Clear();
                var sources = step.MidiSources[i];
                foreach (var src in sources) dst.AddRange(src);
                if (sources.Length > 1) dst.SortByOffset();
            }

            foreach (var output in ctx.AudioOutputs) output.AsSpan(0, frames).Clear();
            foreach (var output in ctx.MidiOutputs) output.Clear();

            var mode = step.Model.Mode;
            var (processedTarget, dryTarget) = Weights(mode);
            // 音声出力がなければフェードは不要。ミュート直後の転送・録音などの副作用も実行しない。
            if (ctx.AudioOutputs.Length == 0)
                (step.ProcessedWeight, step.DryWeight) = (processedTarget, dryTarget);
            if (step.ProcessedWeight == processedTarget && step.DryWeight == dryTarget)
            {
                // 切り替えの途中ではない
                switch (mode)
                {
                    case NodeMode.Mute:
                        FeedBypassDelays(step, frames);
                        continue;
                    case NodeMode.Bypass:
                        Dry(step, frames, ctx.AudioOutputs);
                        PassMidi(step);
                        continue;
                }
                // 遅延のあるノードは、いつでもバイパスへ切り替えられるよう、通常のときも遅延線に入力を流しておく
                FeedBypassDelays(step, frames);
                RunNode(step, frames);
                continue;
            }

            // 切り替えの途中: 処理した音と、入力をそのまま渡す音を、重みを少しずつ動かしながら混ぜる。
            // 処理した音を消していく間も、ノードを動かす (いきなり止めると、音が切れてプチッとなるため)
            RunNode(step, frames);
            Dry(step, frames, step.DryBuffers);
            Crossfade(step, frames, processedTarget, dryTarget);
            // MIDI は混ぜられないので、行き先のモードにすぐ合わせる
            if (mode != NodeMode.Normal)
            {
                foreach (var output in ctx.MidiOutputs) output.Clear();
                if (mode == NodeMode.Bypass) PassMidi(step);
            }
        }
    }

    /// <summary>ノードを処理する。例外を出したノードは止めて無音にし、エンジンは動かし続ける。</summary>
    void RunNode(Step step, int frames)
    {
        if (step.Failed) return;
        var ctx = step.Context;
        try
        {
            step.Node.Process(ctx);
        }
        catch (Exception ex)
        {
            step.Failed = true;
            FailedNodeId = step.NodeId;
            FailureMessage = ex.Message;
            foreach (var output in ctx.AudioOutputs) output.AsSpan(0, frames).Clear();
            foreach (var output in ctx.MidiOutputs) output.Clear();
        }
    }

    /// <summary>入力 i を targets[i] へそのまま写す (音は遅延補償の分だけ遅らせる)。</summary>
    static void Dry(Step step, int frames, float[][] targets)
    {
        var ctx = step.Context;
        for (int i = 0; i < step.BypassDelays.Length; i++)
        {
            var input = ctx.AudioInputs[i].AsSpan(0, frames);
            var target = targets[i].AsSpan(0, frames);
            if (step.BypassDelays[i] is { } delay) delay.Process(input, target);
            else input.CopyTo(target);
        }
    }

    /// <summary>遅延のあるノードの、バイパス用の遅延線に入力を流しておく (切り替えた直後に、古い音が出ないように)。</summary>
    static void FeedBypassDelays(Step step, int frames)
    {
        for (int i = 0; i < step.BypassDelays.Length; i++)
            if (step.BypassDelays[i] is { } delay) delay.Process(step.Context.AudioInputs[i].AsSpan(0, frames), step.DryBuffers[i].AsSpan(0, frames));
    }

    /// <summary>MIDI 入力 i を MIDI 出力 i へそのまま渡す。</summary>
    static void PassMidi(Step step)
    {
        var ctx = step.Context;
        for (int i = 0; i < Math.Min(ctx.MidiInputs.Length, ctx.MidiOutputs.Length); i++)
            ctx.MidiOutputs[i].AddRange(ctx.MidiInputs[i]);
    }

    /// <summary>
    /// 出力 = 処理した音 × 重み + そのまま渡す音 × 重み。重みは 1 サンプルごとに、FadeFrames で行き先に届く速さで直線に動かす。
    /// 対応する入力のない出力は、処理した音の重みだけをかける。
    /// </summary>
    void Crossfade(Step step, int frames, float processedTarget, float dryTarget)
    {
        var ctx = step.Context;
        var stepSize = 1f / FadeFrames;
        var startProcessed = step.ProcessedWeight;
        var startDry = step.DryWeight;
        for (int c = 0; c < ctx.AudioOutputs.Length; c++)
        {
            var output = ctx.AudioOutputs[c];
            var dry = c < step.DryBuffers.Length ? step.DryBuffers[c] : null;
            float wp = startProcessed, wd = startDry;
            for (int f = 0; f < frames; f++)
            {
                wp = Toward(wp, processedTarget, stepSize);
                wd = Toward(wd, dryTarget, stepSize);
                output[f] = output[f] * wp + (dry != null ? dry[f] * wd : 0f);
            }
            step.ProcessedWeight = wp;
            step.DryWeight = wd;
        }
    }

    static float Toward(float value, float target, float step) =>
        value < target ? Math.Min(value + step, target) : Math.Max(value - step, target);

    internal sealed class Step(NodeModel model, IAudioNode node, ProcessContext context, List<PortInfo> audioOutputPorts, List<PortInfo> midiOutputPorts)
    {
        public NodeModel Model { get; } = model;
        public Guid NodeId { get; } = model.Id;
        public IAudioNode Node { get; } = node;
        public ProcessContext Context { get; } = context;
        public List<PortInfo> AudioOutputPorts { get; } = audioOutputPorts;
        public List<PortInfo> MidiOutputPorts { get; } = midiOutputPorts;
        public float[][][] AudioSources { get; set; } = [];
        public DelayLine?[][] AudioDelays { get; set; } = [];
        public MidiBuffer[][] MidiSources { get; set; } = [];

        /// <summary>バイパスのときに、入力 i を遅らせる遅延 (ノードに遅延がなければ null)。長さは、バイパスで渡すチャンネルの数。</summary>
        public DelayLine?[] BypassDelays { get; set; } = [];

        /// <summary>入力をそのまま渡す側の音の置き場 (BypassDelays と同じ数)。</summary>
        public float[][] DryBuffers { get; set; } = [];

        /// <summary>今の、処理した音の重みと、入力をそのまま渡す音の重み (切り替えのフェードの途中の値)。</summary>
        public float ProcessedWeight { get; set; }

        public float DryWeight { get; set; }

        /// <summary>このノードの出力が、グラフの入口から遅れている量 (サンプル数)。</summary>
        public int OutLatency { get; set; }

        /// <summary>遅延補償で遅らせた入力の置き場。</summary>
        public float[] Scratch { get; } = new float[context.AudioInputs.Length == 0 ? 0 : context.AudioInputs[0].Length];
        public bool Failed { get; set; }
    }
}
