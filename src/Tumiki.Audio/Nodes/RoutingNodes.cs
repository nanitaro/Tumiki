// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Text.Json.Nodes;
using Tumiki.Audio.Engine;
using Tumiki.Core.Graph;

namespace Tumiki.Audio.Nodes;

/// <summary>ミキサー。複数の入力を、チャンネルごとに足し合わせて、マスターのゲインを掛けて出す。</summary>
public sealed class MixerNode : IAudioNode
{
    public const string TypeId = "util.mixer";

    readonly int _inputs;
    readonly int _channels;
    float _target;
    float _current;

    public MixerNode(JsonObject settings)
    {
        _inputs = Math.Clamp(NodeSettings.GetInt(settings, "inputs", 4), 1, 16);
        _channels = Math.Clamp(NodeSettings.GetInt(settings, "channels", 2), 1, 8);
        _target = _current = GainNode.DbToGain(NodeSettings.GetDouble(settings, "gainDb", 0));
        Ports =
        [
            .. Enumerable.Range(0, _inputs).SelectMany(i => Enumerable.Range(0, _channels).Select(c => PortInfo.AudioIn($"in{i + 1}_{c + 1}", $"{i + 1}-{c + 1}"))),
            .. Enumerable.Range(0, _channels).Select(c => PortInfo.AudioOut($"out{c + 1}", $"{c + 1}")),
        ];
    }

    public IReadOnlyList<PortInfo> Ports { get; }

    public bool TryApplySettings(JsonObject settings)
    {
        if (Math.Clamp(NodeSettings.GetInt(settings, "inputs", 4), 1, 16) != _inputs
            || Math.Clamp(NodeSettings.GetInt(settings, "channels", 2), 1, 8) != _channels) return false;
        Volatile.Write(ref _target, GainNode.DbToGain(NodeSettings.GetDouble(settings, "gainDb", 0)));
        return true;
    }

    public void Prepare(EngineFormat format) { }

    public void Process(ProcessContext context)
    {
        var target = Volatile.Read(ref _target);
        var start = _current;
        var frames = context.Frames;
        var step = (target - start) / frames;
        for (int c = 0; c < _channels; c++)
        {
            var output = context.Output(c);
            output.Clear();
            for (int i = 0; i < _inputs; i++)
            {
                var input = context.Input(i * _channels + c);
                for (int f = 0; f < frames; f++) output[f] += input[f];
            }
            if (start == target)
            {
                for (int f = 0; f < frames; f++) output[f] *= target;
            }
            else
            {
                for (int f = 0; f < frames; f++) output[f] *= start + step * f;
            }
        }
        _current = target;
    }

    public void Dispose() { }
}

/// <summary>
/// MIDI チャンネルの絞り込みと振り替え。from のチャンネル (0 ならすべて) のメッセージを、to のチャンネル (0 なら今のまま) にして流す。
/// from を決めたとき、ほかのチャンネルのメッセージは、passOthers が true なら そのまま流し、false なら捨てる。
/// チャンネルのないメッセージ (システムメッセージ) は、そのまま流す。
/// </summary>
public sealed class MidiChannelNode : IAudioNode
{
    public const string TypeId = "util.midichannel";

    int _from;
    int _to;
    bool _passOthers;

    public MidiChannelNode(JsonObject settings) => Apply(settings);

    public IReadOnlyList<PortInfo> Ports { get; } = [PortInfo.MidiIn("in", "MIDI"), PortInfo.MidiOut("out", "MIDI")];

    void Apply(JsonObject settings)
    {
        Volatile.Write(ref _from, Math.Clamp(NodeSettings.GetInt(settings, "from", 0), 0, 16));
        Volatile.Write(ref _to, Math.Clamp(NodeSettings.GetInt(settings, "to", 0), 0, 16));
        Volatile.Write(ref _passOthers, settings["passOthers"]?.GetValue<bool>() ?? false);
    }

    public bool TryApplySettings(JsonObject settings)
    {
        Apply(settings);
        return true;
    }

    public void Prepare(EngineFormat format) { }

    public void Process(ProcessContext context)
    {
        var from = Volatile.Read(ref _from);
        var to = Volatile.Read(ref _to);
        var passOthers = Volatile.Read(ref _passOthers);
        var output = context.MidiOutputs[0];
        var input = context.MidiInputs[0];
        foreach (ref readonly var m in input.Messages)
        {
            if (!m.IsChannelMessage || from == 0 || m.Channel == from - 1)
            {
                if (m.IsChannelMessage && to != 0) output.Add(m with { Status = (byte)(m.Command | (to - 1)) });
                else output.AddFrom(input, m); // SysEx などのチャンネルのないメッセージは、本体ごと、そのまま流す
            }
            else if (passOthers)
            {
                output.AddFrom(input, m);
            }
        }
    }

    public void Dispose() { }
}

/// <summary>レベルメーター。音はそのまま通して、チャンネルごとのピークを記録する (画面スレッドが読んで、読むたびに 0 に戻る)。</summary>
public sealed class LevelMeterNode : IAudioNode
{
    public const string TypeId = "util.levelmeter";

    readonly int _channels;
    readonly float[] _peaks;
    // パフォーマンス画面用の、もう 1 組のピーク。TakePeak は、読むと 0 に戻るので、設定欄と同時に読むと、値を奪い合う。別に持てば、どちらも正しく読める
    readonly float[] _viewPeaks;

    public LevelMeterNode(JsonObject settings)
    {
        _channels = Math.Clamp(NodeSettings.GetInt(settings, "channels", 2), 1, 8);
        _peaks = new float[_channels];
        _viewPeaks = new float[_channels];
        Ports =
        [
            .. Enumerable.Range(0, _channels).Select(i => PortInfo.AudioIn($"in{i + 1}", $"{i + 1}")),
            .. Enumerable.Range(0, _channels).Select(i => PortInfo.AudioOut($"out{i + 1}", $"{i + 1}")),
        ];
    }

    public IReadOnlyList<PortInfo> Ports { get; }

    public int Channels => _channels;

    public bool TryApplySettings(JsonObject settings) => Math.Clamp(NodeSettings.GetInt(settings, "channels", 2), 1, 8) == _channels;

    public void Prepare(EngineFormat format) { }

    public void Process(ProcessContext context)
    {
        for (int c = 0; c < _channels; c++)
        {
            var input = context.Input(c);
            input.CopyTo(context.Output(c));
            var peak = 0f;
            foreach (var s in input) peak = Math.Max(peak, Math.Abs(s));
            // 画面スレッドが読んで 0 に戻す前の値より大きいときだけ更新する (読み手が先に戻した場合は、新しい値になる)
            if (peak > Volatile.Read(ref _peaks[c])) Volatile.Write(ref _peaks[c], peak);
            if (peak > Volatile.Read(ref _viewPeaks[c])) Volatile.Write(ref _viewPeaks[c], peak);
        }
    }

    /// <summary>前に読んでからの、チャンネルごとのピーク (線形)。読むと 0 に戻る。</summary>
    public float TakePeak(int channel) => Interlocked.Exchange(ref _peaks[channel], 0f);

    /// <summary>パフォーマンス画面用。<see cref="TakePeak"/> とは別に、前に読んでからのピークを返し、読むと 0 に戻る (設定欄と奪い合わない)。</summary>
    public float TakeViewPeak(int channel) => Interlocked.Exchange(ref _viewPeaks[channel], 0f);

    public void Dispose() { }
}
