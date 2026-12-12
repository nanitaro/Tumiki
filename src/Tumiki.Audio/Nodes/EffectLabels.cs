// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Globalization;

namespace Tumiki.Audio.Nodes;

/// <summary>
/// エフェクトのつまみの、画面に出す日本語の名前 (NAudio のつまみの名前は英語)。表にない名前は、英語のまま出す
/// (新しいエフェクトを足したときに、表を直し忘れても、動く)。保存ファイルには、英語の名前 (つまみの本来の名前) で入るので、ここを直しても影響しない。
/// </summary>
public static class EffectLabels
{
    static readonly Dictionary<string, string> s_labels = new(StringComparer.Ordinal)
    {
        // 共通
        ["Mix"] = "ドライ / ウェット",
        ["Gain"] = "ゲイン",
        ["Width"] = "幅",
        ["Frequency"] = "周波数",
        ["Level"] = "レベル",
        ["Output"] = "出力",
        ["Attack"] = "アタック",
        ["Release"] = "リリース",
        ["Threshold"] = "スレッショルド",
        ["Ratio"] = "レシオ",
        ["Depth"] = "深さ",
        ["Rate"] = "速さ",
        ["Feedback"] = "フィードバック",
        ["Damping"] = "ダンピング (高域の減衰)",
        ["Pan"] = "パン",
        ["Pitch"] = "ピッチ",
        ["Tone"] = "音色",
        ["Drive"] = "ドライブ",
        ["Curve"] = "カーブ",
        ["Waveform"] = "波形",
        // ダイナミクス
        ["Knee"] = "ニー",
        ["Make-up"] = "メイクアップ",
        ["Detector"] = "検出方式",
        ["Gain Reduction"] = "ゲインリダクション",
        ["Ceiling"] = "シーリング (上限)",
        ["Look-ahead"] = "ルックアヘッド",
        ["True Peak"] = "トゥルーピーク",
        ["Range"] = "レンジ",
        ["Hysteresis"] = "ヒステリシス",
        ["Hold"] = "ホールド",
        ["Crossover"] = "クロスオーバー",
        ["Sustain"] = "サステイン",
        ["Fast"] = "速い検出",
        ["Slow"] = "遅い検出",
        ["Target"] = "目標レベル",
        ["Max Gain"] = "最大ゲイン",
        ["Min Gain"] = "最小ゲイン",
        ["Voice Detect"] = "音声の検出",
        // EQ
        ["Low Freq"] = "低域の周波数",
        ["Low Gain"] = "低域のゲイン",
        ["Mid 1 Freq"] = "中域 1 の周波数",
        ["Mid 1 Gain"] = "中域 1 のゲイン",
        ["Mid 1 Q"] = "中域 1 の Q",
        ["Mid 2 Freq"] = "中域 2 の周波数",
        ["Mid 2 Gain"] = "中域 2 のゲイン",
        ["Mid 2 Q"] = "中域 2 の Q",
        ["High Freq"] = "高域の周波数",
        ["High Gain"] = "高域のゲイン",
        // 空間・モジュレーション
        ["Room Size"] = "部屋の広さ",
        ["Decay"] = "減衰時間",
        ["Size"] = "大きさ",
        ["Mod Depth"] = "揺れの深さ",
        ["Mod Rate"] = "揺れの速さ",
        ["Pre-Delay"] = "プリディレイ",
        ["Delay"] = "ディレイ時間",
        ["Tempo Sync"] = "テンポに同期",
        ["Tempo"] = "テンポ",
        ["Division"] = "音符の長さ",
        ["Ping-Pong"] = "ピンポン",
        ["Actual Delay"] = "実際のディレイ時間",
        ["Base Delay"] = "基本の遅れ",
        ["Stages"] = "段数",
        ["Min Freq"] = "最低の周波数",
        ["Max Freq"] = "最高の周波数",
        ["Auto-Pan"] = "オートパン",
        // 歪み・そのほか
        ["Oversample"] = "オーバーサンプリング",
        ["Bit Depth"] = "ビット深度",
        ["Sample Rate"] = "サンプルレート",
        ["Smooth"] = "なめらかにする",
        ["Cut-off"] = "カットオフ",
        ["Aggressiveness"] = "抑制の強さ",
        ["Spectral Floor"] = "スペクトルの下限",
        ["Noise Adapt"] = "ノイズへの追従",
        ["Swap L/R"] = "左右を入れ替える",
        ["Invert L"] = "左の位相を反転",
        ["Invert R"] = "右の位相を反転",
    };

    /// <summary>
    /// 画面に出す名前。表示言語が日本語なら表の日本語 (表になければ英語のまま)、それ以外は英語の本来の名前。
    /// 英語の名前はもとから画面に出せる形なので、英語の表 (resx) には写さない。
    /// </summary>
    public static string Of(string name) =>
        CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ja" && s_labels.TryGetValue(name, out var label) ? label : name;

    /// <summary>表にある名前か (テストが、全エフェクトのつまみの名前を確かめるため)。</summary>
    public static bool Has(string name) => s_labels.ContainsKey(name);
}
