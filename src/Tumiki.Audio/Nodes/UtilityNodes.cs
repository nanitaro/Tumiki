// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Text.Json.Nodes;
using Tumiki.Audio.Engine;
using Tumiki.Core.Graph;

namespace Tumiki.Audio.Nodes;

/// <summary>ゲイン。チャンネルごとに入力に係数を掛ける。係数の変化はブロック内で直線的に変える (ノイズ防止)。</summary>
public sealed class GainNode : IAudioNode
{
    public const string TypeId = "util.gain";

    readonly int _channels;
    float _target;
    float _current;

    public GainNode(JsonObject settings)
    {
        _channels = Math.Clamp(NodeSettings.GetInt(settings, "channels", 2), 1, 32);
        _target = _current = DbToGain(NodeSettings.GetDouble(settings, "gainDb", 0));
        Ports =
        [
            .. Enumerable.Range(0, _channels).Select(i => PortInfo.AudioIn($"in{i + 1}", $"{i + 1}")),
            .. Enumerable.Range(0, _channels).Select(i => PortInfo.AudioOut($"out{i + 1}", $"{i + 1}")),
        ];
    }

    public IReadOnlyList<PortInfo> Ports { get; }

    public static float DbToGain(double db) => db <= -96 ? 0 : (float)Math.Pow(10, db / 20);

    public bool TryApplySettings(JsonObject settings)
    {
        if (NodeSettings.GetInt(settings, "channels", 2) != _channels) return false;
        Volatile.Write(ref _target, DbToGain(NodeSettings.GetDouble(settings, "gainDb", 0)));
        return true;
    }

    public void Prepare(EngineFormat format) { }

    public void Process(ProcessContext context)
    {
        var target = Volatile.Read(ref _target);
        var start = _current;
        var frames = context.Frames;
        for (int c = 0; c < _channels; c++)
        {
            var input = context.Input(c);
            var output = context.Output(c);
            if (start == target)
            {
                for (int f = 0; f < frames; f++) output[f] = input[f] * target;
            }
            else
            {
                var step = (target - start) / frames;
                for (int f = 0; f < frames; f++) output[f] = input[f] * (start + step * f);
            }
        }
        _current = target;
    }

    public void Dispose() { }
}

/// <summary>テスト信号 (サイン波)。動作確認用。</summary>
public sealed class TestToneNode : IAudioNode
{
    public const string TypeId = "util.testtone";

    readonly int _channels;
    double _frequency;
    float _level;
    double _phase;
    int _sampleRate = 48000;

    public TestToneNode(JsonObject settings)
    {
        _channels = Math.Clamp(NodeSettings.GetInt(settings, "channels", 2), 1, 32);
        Apply(settings);
        Ports = Enumerable.Range(0, _channels).Select(i => PortInfo.AudioOut($"out{i + 1}", $"{i + 1}")).ToList();
    }

    public IReadOnlyList<PortInfo> Ports { get; }

    void Apply(JsonObject settings)
    {
        Volatile.Write(ref _frequency, Math.Clamp(NodeSettings.GetDouble(settings, "frequency", 440), 1, 20000));
        Volatile.Write(ref _level, GainNode.DbToGain(NodeSettings.GetDouble(settings, "levelDb", -18)));
    }

    public bool TryApplySettings(JsonObject settings)
    {
        if (NodeSettings.GetInt(settings, "channels", 2) != _channels) return false;
        Apply(settings);
        return true;
    }

    public void Prepare(EngineFormat format) => _sampleRate = format.SampleRate;

    public void Process(ProcessContext context)
    {
        var increment = 2 * Math.PI * Volatile.Read(ref _frequency) / _sampleRate;
        var level = Volatile.Read(ref _level);
        var first = context.Output(0);
        var phase = _phase;
        for (int f = 0; f < context.Frames; f++)
        {
            first[f] = (float)Math.Sin(phase) * level;
            phase += increment;
        }
        _phase = phase % (2 * Math.PI);
        for (int c = 1; c < _channels; c++) first.CopyTo(context.Output(c));
    }

    public void Dispose() { }
}
