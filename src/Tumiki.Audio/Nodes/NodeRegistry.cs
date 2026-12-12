// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Text.Json.Nodes;
using Tumiki.Audio.Engine;
using Tumiki.Audio.Resources;

namespace Tumiki.Audio.Nodes;

/// <summary>ノードの種類。</summary>
/// <param name="InPalette">false の種類は、ノード一覧には出さない (プラグインのように、別の画面から作るもの)。</param>
/// <param name="PendingPorts">
/// 作るのに時間がかかる種類 (プラグイン) で、作っている間に仮のノードに持たせるポートを返す。
/// null の種類は、いつも画面スレッドですぐに作る。
/// </param>
/// <param name="Aliases">
/// 検索で見つかるための別名 (空白で区切る)。名前が日本語のノードを、英字 (gain) やひらがな (げいん) でも探せるようにする。画面には出さない。
/// </param>
/// <param name="NameKey">
/// 名前の、文言の表のキー (内蔵の種類だけ)。プロジェクトを開いたときに、既定名のままのノードを今の表示言語の名前にするために使う (<see cref="NodeDefaultNames"/>)。
/// プラグインは、ノードの名前がプラグインの名前なので null。
/// </param>
/// <param name="CreateOnUiThread">
/// PendingPorts のある種類で、true を返す設定のときは、仮のノードを置いたあと、別のスレッドではなく画面スレッドで (後から) 作る。
/// 本体の中で動くプラグインは、作られたスレッドを自分の画面のスレッドとして覚えるため、メッセージループのない別のスレッドで作ると、エディタが動かない。
/// </param>
public sealed record NodeTypeInfo(
    string TypeId, string DisplayName, string Category, Func<JsonObject, IAudioNode> Create, bool InPalette = true,
    Func<JsonObject, IReadOnlyList<Tumiki.Core.Graph.PortInfo>>? PendingPorts = null,
    Func<JsonObject, bool>? CreateOnUiThread = null,
    string Aliases = "",
    string? NameKey = null);

/// <summary>作れるノードの種類の一覧。</summary>
public static class NodeRegistry
{
    static readonly List<NodeTypeInfo> s_types = [.. Builtin];

    public static IReadOnlyList<NodeTypeInfo> Types => s_types;

    /// <summary>別のライブラリのノード (プラグインなど) を登録する。同じ種類 ID は上書きする。</summary>
    public static void Register(NodeTypeInfo type)
    {
        s_types.RemoveAll(t => t.TypeId == type.TypeId);
        s_types.Add(type);
    }

    /// <summary>
    /// 一覧に出す分類 (この順に並べる)。分類は画面の表示だけに使い、保存ファイルには入らない (種類 ID だけを保存する)。
    /// 名前は今の表示言語のもの (表示言語は起動のときに決まり、動作中には変わらない)。
    /// </summary>
    public static class Categories
    {
        public static string Io { get; } = Strings.Category_Io;
        public static string Process { get; } = Strings.Category_Process;
        public static string Effects { get; } = Strings.Category_Effects;
        public static string MidiTools { get; } = Strings.Category_MidiTools;
        public static string Files { get; } = Strings.Category_Files;
        public static string Analysis { get; } = Strings.Category_Analysis;
        public static string Sources { get; } = Strings.Category_Sources;

        public static IReadOnlyList<string> All { get; } = [Io, Process, Effects, MidiTools, Files, Analysis, Sources];
    }

    /// <summary>
    /// 内蔵の種類を作る。名前と分類は表 (<paramref name="nameKey"/>、<paramref name="categoryKey"/>) から今の表示言語で引き、
    /// 検索の別名には、両方の言語の名前と分類を足す (英語の画面でも「ゲイン」「音の加工」で、日本語の画面でも「Gain」で見つかる)。
    /// </summary>
    static NodeTypeInfo T(string typeId, string nameKey, string categoryKey, Func<JsonObject, IAudioNode> create,
        bool inPalette = true, Func<JsonObject, IReadOnlyList<Tumiki.Core.Graph.PortInfo>>? pendingPorts = null, string aliases = "") =>
        new(typeId, Strings.ResourceManager.GetString(nameKey)!, Strings.ResourceManager.GetString(categoryKey)!, create, inPalette, pendingPorts,
            Aliases: inPalette ? $"{aliases} {SearchNames.Of(nameKey, categoryKey)}" : aliases, NameKey: nameKey);

    // 分類ごとにまとめて並べる (「すべて」の表示が、そのまま、分類ごとのまとまりになる)
    static IEnumerable<NodeTypeInfo> Builtin =>
    [
        T(AudioInputNode.TypeId, "Node_AudioInput", "Category_Io", s => new AudioInputNode(s), aliases: "audio input in mic マイク にゅうりょく 入力"),
        T(AudioOutputNode.TypeId, "Node_AudioOutput", "Category_Io", s => new AudioOutputNode(s), aliases: "audio output out speaker スピーカー しゅつりょく 出力"),
        T(MidiInputNode.TypeId, "Node_MidiInput", "Category_Io", s => new MidiInputNode(s), aliases: "midi input in keyboard キーボード にゅうりょく 入力"),
        T(MidiOutputNode.TypeId, "Node_MidiOutput", "Category_Io", s => new MidiOutputNode(s), aliases: "midi output out しゅつりょく 出力"),
        T(GainNode.TypeId, "Node_Gain", "Category_Process", s => new GainNode(s), aliases: "gain volume level げいん ぼりゅーむ 音量 おんりょう"),
        T(MixerNode.TypeId, "Node_Mixer", "Category_Process", s => new MixerNode(s), aliases: "mixer mix みきさー 混ぜる まぜる"),
        T(DelayNode.TypeId, "Node_Delay", "Category_Process", s => new DelayNode(s), aliases: "delay latency offset time align ちえん 遅延 ずらす じかんあわせ 時間合わせ でぃれい"),
        T(CommentNode.TypeId, "Node_Comment", "Category_Process", s => new CommentNode(s), aliases: "comment note memo frame group こめんと めも 枠 わく メモ"),
        // エフェクト (NAudio の AudioEffect を、ステレオのノードとして包む。一覧は EffectCatalog)
        .. EffectCatalog.All.Select(e => new NodeTypeInfo(e.TypeId, e.DisplayName, Categories.Effects, s => new EffectNode(s, e.Create),
            Aliases: $"{e.Aliases} {SearchNames.Of("Category_Effects")}", NameKey: $"Effect_{e.Key}")),
        // サブグラフは、複数のノードを選んで「まとめる」で作る (一覧からは作らない)
        T(SubgraphNode.TypeId, "Node_Subgraph", "Category_Process", s => new SubgraphNode(s), inPalette: false),
        T(MidiChannelNode.TypeId, "Node_MidiChannel", "Category_MidiTools", s => new MidiChannelNode(s), aliases: "midi channel remap ちゃんねる チャンネル 変換 へんかん"),
        T(MidiChannelFilterNode.TypeId, "Node_MidiChannelFilter", "Category_MidiTools", s => new MidiChannelFilterNode(s), aliases: "midi channel filter ちゃんねる チャンネル ふぃるたー フィルター 絞り込み"),
        T(MidiTransposeNode.TypeId, "Node_MidiTranspose", "Category_MidiTools", s => new MidiTransposeNode(s), aliases: "transpose pitch shift key とらんすぽーず 移調 いちょう"),
        T(MidiVelocityNode.TypeId, "Node_MidiVelocity", "Category_MidiTools", s => new MidiVelocityNode(s), aliases: "velocity curve べろしてぃ 強さ つよさ カーブ かーぶ"),
        T(MidiSplitNode.TypeId, "Node_MidiSplit", "Category_MidiTools", s => new MidiSplitNode(s), aliases: "split zone layer ふりわけ 振り分け 分割 ぶんかつ スプリット すぷりっと"),
        T(MidiCcNode.TypeId, "Node_MidiCc", "Category_MidiTools", s => new MidiCcNode(s), aliases: "cc control change こんとろーるちぇんじ 変換 へんかん"),
        T(MidiArpeggiatorNode.TypeId, "Node_MidiArpeggiator", "Category_MidiTools", s => new MidiArpeggiatorNode(s), aliases: "arpeggiator arpeggio arp あるぺじえーたー あるぺじお"),
        T(MidiResetNode.TypeId, "Node_MidiReset", "Category_MidiTools", s => new MidiResetNode(s), aliases: "midi reset gm gm2 gs xg sysex system on mode りせっと リセット えくすくるーしぶ"),
        T(FilePlayerNode.TypeId, "Node_FilePlayer", "Category_Files", s => new FilePlayerNode(s), aliases: "file player play wav mp3 ふぁいる さいせい 再生"),
        T(FileRecorderNode.TypeId, "Node_FileRecorder", "Category_Files", s => new FileRecorderNode(s), aliases: "file recorder record rec wav ふぁいる ろくおん 録音"),
        T(MidiFilePlayerNode.TypeId, "Node_MidiFilePlayer", "Category_Files", s => new MidiFilePlayerNode(s), aliases: "midi file player play smf mid みでぃ ふぁいる さいせい 再生"),
        T(MidiFileRecorderNode.TypeId, "Node_MidiFileRecorder", "Category_Files", s => new MidiFileRecorderNode(s), aliases: "midi file recorder record rec smf mid みでぃ ふぁいる ろくおん 録音"),
        T(LevelMeterNode.TypeId, "Node_LevelMeter", "Category_Analysis", s => new LevelMeterNode(s), aliases: "level meter peak れべる めーたー ピーク"),
        T(LoudnessMeterNode.TypeId, "Node_LoudnessMeter", "Category_Analysis", s => new LoudnessMeterNode(s), aliases: "loudness meter lufs lkfs true peak lra らうどねす めーたー"),
        T(AnalyzerNode.TypeId, "Node_Analyzer", "Category_Analysis", s => new AnalyzerNode(s), aliases: "analyzer spectrum scope oscilloscope fft あならいざー スペクトラム 波形 はけい"),
        T(MidiMonitorNode.TypeId, "Node_MidiMonitor", "Category_Analysis", s => new MidiMonitorNode(s), aliases: "midi monitor log もにたー ログ"),
        T(TestToneNode.TypeId, "Node_TestTone", "Category_Sources", s => new TestToneNode(s), aliases: "test tone sine oscillator generator てすと しんごう サイン波"),
        T(SoundFontNode.TypeId, "Node_SoundFont", "Category_Sources", s => new SoundFontNode(s),
            pendingPorts: _ => SoundFontNode.FixedPorts, aliases: "soundfont sampler sf2 sfz wav midi synth サウンドフォント 音源 おんげん"),
        T(MetronomeNode.TypeId, "Node_Metronome", "Category_Sources", s => new MetronomeNode(s), aliases: "metronome click めとろのーむ クリック"),
        T(KeyboardNode.TypeId, "Node_Keyboard", "Category_Sources", s => new KeyboardNode(s), aliases: "keyboard piano keys on-screen きーぼーど ピアノ けんばん"),
    ];

    public static NodeTypeInfo? Find(string typeId) => Types.FirstOrDefault(t => t.TypeId == typeId);
}
