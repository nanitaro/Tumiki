// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Text.Json.Nodes;
using Tumiki.Audio.Engine;
using Tumiki.Core.Graph;

namespace Tumiki.Audio.Nodes;

/// <summary>
/// ラウドネスメーター (ITU-R BS.1770 / EBU R128)。ステレオの入力を測って、そのまま出力へ通す。
/// 測る値は <see cref="LoudnessMeter"/>。エンジンを開始するたびに測り直し、「リセット」でも測り直せる。
/// 設定「再生中だけ測る」を入れると、トランスポートが再生中のあいだだけ測る。
/// </summary>
public sealed class LoudnessMeterNode : IAudioNode
{
    public const string TypeId = "util.loudness";

    LoudnessMeter? _meter;
    int _whilePlaying;
    int _reset;

    public LoudnessMeterNode(JsonObject settings)
    {
        Apply(settings);
        Ports = [PortInfo.AudioIn("in1", "L"), PortInfo.AudioIn("in2", "R"), PortInfo.AudioOut("out1", "L"), PortInfo.AudioOut("out2", "R")];
    }

    public IReadOnlyList<PortInfo> Ports { get; }

    void Apply(JsonObject settings) =>
        Volatile.Write(ref _whilePlaying, settings["whilePlaying"] is JsonValue v && v.TryGetValue<bool>(out var on) && on ? 1 : 0);

    public bool TryApplySettings(JsonObject settings)
    {
        Apply(settings);
        return true;
    }

    /// <summary>エンジンを開始するたびに、測り直す (サンプルレートが変わっても、新しい値で作り直す)。</summary>
    public void Prepare(EngineFormat format) => Volatile.Write(ref _meter, new LoudnessMeter(format.SampleRate));

    /// <summary>測り直してほしいと頼む (画面スレッドから)。次のブロックの先頭で、オーディオスレッドが測り直す。</summary>
    public void RequestReset() => Interlocked.Exchange(ref _reset, 1);

    public double Momentary => Volatile.Read(ref _meter)?.Momentary ?? double.NaN;

    public double ShortTerm => Volatile.Read(ref _meter)?.ShortTerm ?? double.NaN;

    public double Integrated => Volatile.Read(ref _meter)?.Integrated ?? double.NaN;

    public double LoudnessRange => Volatile.Read(ref _meter)?.LoudnessRange ?? double.NaN;

    public double TruePeakDb => Volatile.Read(ref _meter)?.TruePeakDb ?? double.NaN;

    public void Process(ProcessContext context)
    {
        var left = context.Input(0);
        var right = context.Input(1);
        left.CopyTo(context.Output(0));
        right.CopyTo(context.Output(1));

        var meter = Volatile.Read(ref _meter);
        if (meter == null) return;
        if (Interlocked.Exchange(ref _reset, 0) != 0) meter.Reset();
        if (Volatile.Read(ref _whilePlaying) != 0 && !context.Transport.IsPlaying) return;
        meter.Process(left, right);
    }

    public void Dispose() { }
}
