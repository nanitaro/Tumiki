// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Text.Json.Nodes;
using NAudio.Effects;
using NAudio.Wave;
using Tumiki.Audio.Engine;
using Tumiki.Core.Graph;

namespace Tumiki.Audio.Nodes;

/// <summary>
/// NAudio のエフェクト (<see cref="AudioEffect"/>。インターリーブの float を、その場で処理する) を、ステレオのノードとして包む。
/// どのエフェクトも、この 1 つの型で動かす (作り方は <see cref="EffectCatalog"/>)。つまみは、エフェクトが持つ <see cref="IParameterized.Parameters"/> から作る。
/// <para>
/// 設定 JSON: <c>params</c> (つまみの名前 → 値)、<c>mix</c> (0〜1。ドライ / ウェット)。ない項目は、エフェクトの既定値。
/// </para>
/// <para>
/// つまみの変更は、エンジンが動いているあいだは <see cref="ParameterDispatchQueue"/> を通して、オーディオスレッドの先頭 (<c>Drain</c>) で適用する
/// (係数の計算や、遅延バッファの作り直しが、処理と同時に起きないように)。止まっているあいだは、その場で適用する (キューに貯めすぎて、
/// 最後の値が捨てられるのを避けるため)。
/// </para>
/// </summary>
public sealed class EffectNode : IAudioNode, ILatencyNode, IEngineStopAwareNode
{
    readonly AudioEffect _effect;
    readonly IParameterized _parameterized;
    readonly ParameterDispatchQueue _queue = new();
    JsonObject _settings = [];
    float[] _scratch = [];
    int _latency;
    bool _running;

    public EffectNode(JsonObject settings, Func<AudioEffect> create)
    {
        _effect = create();
        _parameterized = _effect as IParameterized ?? throw new ArgumentException("つまみ (IParameterized) を持たないエフェクトは、使えません");
        // 先に、最初の形式で設定しておく (Parameters の中身が、形式に依存するエフェクトがあるため。ステレオ、48 kHz は仮)
        _effect.Configure(WaveFormat.CreateIeeeFloatWaveFormat(48000, 2));
        Ports =
        [
            PortInfo.AudioIn("in1", "L"), PortInfo.AudioIn("in2", "R"),
            PortInfo.AudioOut("out1", "L"), PortInfo.AudioOut("out2", "R"),
        ];
        Apply(settings);
    }

    public IReadOnlyList<PortInfo> Ports { get; }

    /// <summary>つまみの一覧 (読み取り専用のメーターを含む)。画面が、設定欄の行を作るのに使う。</summary>
    public IReadOnlyList<EffectParameter> Parameters => _parameterized.Parameters;

    /// <summary>ドライ / ウェット (0〜1)。</summary>
    public float Mix => _effect.Mix;

    public int LatencySamples => Volatile.Read(ref _latency);

    public event EventHandler? LatencyChanged;

    /// <summary>設定のつまみの値を、エフェクトへ反映する (エンジンが動いていれば、オーディオスレッドの先頭で効く)。</summary>
    void Apply(JsonObject settings)
    {
        _settings = (JsonObject)settings.DeepClone(); // Prepare (形式を設定し直したあと) で、もう一度反映するため
        Write(settings);
    }

    void Write(JsonObject settings)
    {
        // 設定にない項目は、既定値にする (元に戻したとき、設定に項目がなければ、前の値のままにならないように)
        _effect.Mix = settings["mix"] is JsonValue m && TryNumber(m, out var mix) ? (float)mix : 1f;
        var values = settings["params"] as JsonObject;
        foreach (var parameter in Parameters)
        {
            if (parameter.IsReadOnly) continue;
            parameter.Value = values?[parameter.Name] is JsonValue v && TryNumber(v, out var value) ? (float)value : parameter.DefaultValue;
        }
    }
    /// <summary>整数でも小数でも、数値として読む (メモリ上の整数の JsonValue は、GetDouble では読めないため)。</summary>
    static bool TryNumber(JsonValue v, out double number)
    {
        if (v.TryGetValue<double>(out number) && double.IsFinite(number)) return true;
        if (v.TryGetValue<int>(out var whole))
        {
            number = whole;
            return true;
        }
        number = 0;
        return false;
    }

    public bool TryApplySettings(JsonObject settings)
    {
        Apply(settings);
        return true;
    }

    public void Prepare(EngineFormat format)
    {
        _effect.Configure(WaveFormat.CreateIeeeFloatWaveFormat(format.SampleRate, 2));
        _effect.Reset();
        _scratch = new float[format.MaxFrames * 2];
        // ドライ / ウェットの混ぜ合わせは、初めて使うときに作業用のバッファを確保する。処理が始まってからにならないよう、ここで済ませておく
        var mix = _effect.Mix;
        _effect.Mix = 0.5f;
        _effect.Process(_scratch);
        _effect.Mix = mix;
        _effect.Reset();
        // 設定を、設定した形式で、もう一度反映する (Configure で、つまみの値が既定に戻るエフェクトがあるため。まだキューを付けていないので、その場で効く)
        Write(_settings);
        _queue.Attach(_parameterized);
        _running = true;

        var latency = _effect.LatencySamples;
        if (latency != Volatile.Read(ref _latency))
        {
            Volatile.Write(ref _latency, latency);
            LatencyChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public void Process(ProcessContext context)
    {
        _queue.Drain();
        var frames = context.Frames;
        if (_scratch.Length < frames * 2) _scratch = new float[frames * 2]; // 想定外に大きいブロック (通常は起きない)
        var left = context.Input(0);
        var right = context.Input(1);
        var buffer = _scratch.AsSpan(0, frames * 2);
        for (int i = 0; i < frames; i++)
        {
            buffer[2 * i] = left[i];
            buffer[2 * i + 1] = right[i];
        }
        _effect.Process(buffer);
        var outLeft = context.Output(0);
        var outRight = context.Output(1);
        for (int i = 0; i < frames; i++)
        {
            outLeft[i] = buffer[2 * i];
            outRight[i] = buffer[2 * i + 1];
        }
    }

    /// <summary>エンジンが止まった: 残響などを消し、つまみの変更は、その場で適用する状態に戻す。</summary>
    public void OnEngineStopped()
    {
        if (!_running) return;
        _running = false;
        _queue.Detach(_parameterized);
        _effect.Reset();
    }

    public void Dispose() { }
}
