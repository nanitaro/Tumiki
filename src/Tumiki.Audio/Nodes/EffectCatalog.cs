// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using NAudio.Effects;
using NAudio.Wave;
using Tumiki.Audio.Resources;

namespace Tumiki.Audio.Nodes;

/// <summary>エフェクトのノードの種類 1 つ分。</summary>
/// <param name="Key">種類 ID の後ろ半分 (<c>fx.&lt;Key&gt;</c>)。保存ファイルに入るので、変えない。</param>
public sealed record EffectInfo(string Key, string DisplayName, string Aliases, Func<AudioEffect> Create)
{
    public string TypeId => $"fx.{Key}";
}

/// <summary>
/// 付属のエフェクトの一覧 (NAudio の、つまみ (<see cref="IParameterized"/>) を持つエフェクトと、自前の 2 つ)。
/// <see cref="NodeRegistry"/> が、これを「エフェクト」の分類のノードとして足す。
/// 含めないもの: ゲイン (付属の「ゲイン」がある)、コンボリューション・リバーブ (インパルスの読み込みが要る)、
/// マルチバンド・コンプレッサー (つまみの一覧がない)。この 2 つは、実装しないと決めた。センド / リターンは、ミキサーでつなげば足りる。
/// </summary>
public static class EffectCatalog
{
    public static IReadOnlyList<EffectInfo> All { get; } =
    [
        E("compressor", "compressor comp dynamics こんぷれっさー", () => new CompressorEffect()),
        E("limiter", "limiter りみったー", () => new LimiterEffect()),
        E("gate", "gate noise gate げーと", () => new GateEffect()),
        E("deesser", "de-esser deesser sibilance でぃえっさー", () => new DeEsserEffect()),
        E("transient", "transient shaper attack とらんじぇんと", () => new TransientShaperEffect()),
        E("agc", "agc automatic gain control auto level じどう ゲイン", () => new AutomaticGainControlEffect()),
        E("eq4", "equalizer eq equaliser parametric いこらいざー", () => new FourBandEqEffect()),
        E("reverb", "reverb room hall りばーぶ 残響 ざんきょう", () => new ReverbEffect()),
        E("fdnreverb", "fdn reverb feedback delay network りばーぶ 残響 ざんきょう", () => new FdnReverbEffect()),
        E("delay", "delay echo でぃれい エコー", () => new DelayEffect()),
        E("chorus", "chorus こーらす", () => new ChorusEffect()),
        E("flanger", "flanger ふらんじゃー", () => new FlangerEffect()),
        E("phaser", "phaser ふぇいざー", () => new PhaserEffect()),
        E("tremolo", "tremolo とれもろ", () => new TremoloEffect()),
        E("saturation", "saturation distortion drive overdrive さちゅれーしょん ひずみ 歪み ディストーション", () => new SaturationEffect()),
        E("bitcrusher", "bit crusher bitcrusher lofi びっとくらっしゃー", () => new BitCrusherEffect()),
        E("stereowidth", "stereo width widener ms mid side すてれお はば 幅", () => new StereoWidthEffect()),
        E("pan", "pan panning balance ぱん 定位 ていい", () => new PanEffect()),
        E("monomaker", "mono maker monaural もの", () => new MonoMakerEffect()),
        E("dcblocker", "dc blocker offset highpass でぃーしー", () => new DcBlockerEffect()),
        E("pitchshift", "pitch shift transpose ぴっちしふと", () => new PitchShiftEffect()),
        E("noisesuppression", "noise suppression denoise reduction のいず", () => new NoiseSuppressionEffect()),
        E("comfortnoise", "comfort noise dither こんふぉーとのいず", () => new ComfortNoiseEffect()),
        E("stereotool", "stereo tool swap invert phase flip 位相 反転 入れ替え すてれお", () => new StereoToolEffect()),
    ];

    public static EffectInfo? Find(string typeId) => All.FirstOrDefault(e => e.TypeId == typeId);

    // 名前は表 (Effect_<Key>) から今の表示言語で引く。検索では、どちらの言語の名前でも見つかるようにする
    static EffectInfo E(string key, string aliases, Func<AudioEffect> create) =>
        new(key, Strings.ResourceManager.GetString($"Effect_{key}")!, $"{aliases} {SearchNames.Of($"Effect_{key}")}", create);
}

/// <summary>
/// 4 バンドのイコライザー (ローシェルフ、ピーキング 2 つ、ハイシェルフ)。NAudio の <see cref="Equalizer"/> に、つまみの一覧を足したもの。
/// つまみを変えたら <see cref="Equalizer.Update"/> で、古い特性から新しい特性へクロスフェードする (クリックノイズが出ない)。
/// </summary>
public sealed class FourBandEqEffect : Equalizer, IParameterized
{
    IReadOnlyList<EffectParameter>? _parameters;

    public FourBandEqEffect() : base(
        EqualizerBand.LowShelf(100, 0),
        EqualizerBand.Peaking(500, 1, 0),
        EqualizerBand.Peaking(2000, 1, 0),
        EqualizerBand.HighShelf(8000, 0))
    {
    }

    public IReadOnlyList<EffectParameter> Parameters => _parameters ??=
    [
        Frequency("Low Freq", 0, 20, 1000),
        Gain("Low Gain", 0),
        Frequency("Mid 1 Freq", 1, 40, 8000),
        Gain("Mid 1 Gain", 1),
        Q("Mid 1 Q", 1),
        Frequency("Mid 2 Freq", 2, 100, 16000),
        Gain("Mid 2 Gain", 2),
        Q("Mid 2 Q", 2),
        Frequency("High Freq", 3, 1000, 20000),
        Gain("High Gain", 3),
    ];

    EffectParameter Frequency(string name, int band, float min, float max) =>
        EffectParameter.Continuous(name, "Hz", min, max, () => Bands[band].Frequency, v => { Bands[band].Frequency = v; Update(); });

    EffectParameter Gain(string name, int band) =>
        EffectParameter.Continuous(name, "dB", -18f, 18f, () => Bands[band].GainDb, v => { Bands[band].GainDb = v; Update(); });

    EffectParameter Q(string name, int band) =>
        EffectParameter.Continuous(name, "", 0.1f, 10f, () => Bands[band].Q, v => { Bands[band].Q = v; Update(); });
}

/// <summary>ステレオの、左右の入れ替えと、位相の反転 (左・右それぞれ)。</summary>
public sealed class StereoToolEffect : AudioEffect, IParameterized
{
    IReadOnlyList<EffectParameter>? _parameters;

    public bool SwapChannels { get; set; }

    public bool InvertLeft { get; set; }

    public bool InvertRight { get; set; }

    public IReadOnlyList<EffectParameter> Parameters => _parameters ??=
    [
        EffectParameter.Toggle("Swap L/R", () => SwapChannels, v => SwapChannels = v),
        EffectParameter.Toggle("Invert L", () => InvertLeft, v => InvertLeft = v),
        EffectParameter.Toggle("Invert R", () => InvertRight, v => InvertRight = v),
    ];

    protected override void OnConfigure(WaveFormat format)
    {
    }

    protected override void ProcessBlock(Span<float> buffer)
    {
        if (Channels != 2) return;
        var swap = SwapChannels;
        var left = InvertLeft ? -1f : 1f;
        var right = InvertRight ? -1f : 1f;
        for (var i = 0; i + 1 < buffer.Length; i += 2)
        {
            var l = buffer[i];
            var r = buffer[i + 1];
            if (swap) (l, r) = (r, l);
            buffer[i] = l * left;
            buffer[i + 1] = r * right;
        }
    }
}
