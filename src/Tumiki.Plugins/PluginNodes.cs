// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Text.Json.Nodes;
using Tumiki.Audio.Engine;
using Tumiki.Audio.Nodes;
using Tumiki.Core.Plugins;
using Tumiki.Plugins.Resources;

namespace Tumiki.Plugins;

public static class PluginNodes
{
    /// <summary>プラグインのノードの種類を登録する。アプリの起動時に 1 回呼ぶ。</summary>
    public static void Register()
    {
        NodeRegistry.Register(new NodeTypeInfo(Vst3Node.TypeId, Strings.PluginNode_Vst3, Strings.PluginNode_Category, s => Create("VST3", s), InPalette: false, PendingPorts: PendingPorts, CreateOnUiThread: s => InProcess("VST3", s)));
        NodeRegistry.Register(new NodeTypeInfo(Vst2Node.TypeId, Strings.PluginNode_Vst2, Strings.PluginNode_Category, s => Create("VST2", s), InPalette: false, PendingPorts: PendingPorts, CreateOnUiThread: s => InProcess("VST2", s)));
        NodeRegistry.Register(new NodeTypeInfo(ClapNode.TypeId, Strings.PluginNode_Clap, Strings.PluginNode_Category, s => Create("CLAP", s), InPalette: false, PendingPorts: PendingPorts, CreateOnUiThread: s => InProcess("CLAP", s)));
        NodeRegistry.Register(new NodeTypeInfo(DxNode.TypeId, Strings.PluginNode_Dx, Strings.PluginNode_Category, s => Create("DX", s), InPalette: false, PendingPorts: PendingPorts, CreateOnUiThread: s => InProcess("DX", s)));
        NodeRegistry.Register(new NodeTypeInfo(Lv2Node.TypeId, Strings.PluginNode_Lv2, Strings.PluginNode_Category, s => Create("LV2", s), InPalette: false, PendingPorts: PendingPorts, CreateOnUiThread: s => InProcess("LV2", s)));
    }

    /// <summary>
    /// 本体の中で動かすプラグインは、画面スレッドで作る。プラグイン (JUCE 製など) は、作られたスレッドを自分の画面のスレッドとして覚え、
    /// 再描画や大きさの通知をそこへ送るので、別のスレッドで作ると、エディタがタイトルバーだけになり、画面が固まる。
    /// ブリッジのノードは、実体が別のプロセスにあるので、別のスレッドで作ってよい (画面が止まらない)。
    /// 読み込まない (確かめていない) プラグインは、ビット数を調べるためにファイルを開くこともしない (置き物は軽いので、画面スレッドで作る)。
    /// </summary>
    static bool InProcess(string format, JsonObject settings) => !Trust.IsTrusted(format, settings) || !BridgedPluginNode.NeedsBridge(settings);

    /// <summary>読み込み中の仮のノードのポート: 前回の読み込みで覚えたもの。なければ、種類から決めた標準のもの。</summary>
    static IReadOnlyList<Tumiki.Core.Graph.PortInfo> PendingPorts(JsonObject settings) =>
        PortCache.Read(settings) ?? BridgedPluginNode.DefaultPorts(settings);

    /// <summary>
    /// ノードを作る。32bit のプラグイン (64bit の本体の中では動かせない) と、設定で「別プロセスで動かす」を選んだプラグインは、
    /// ブリッジ (別プロセス) のノードにする。それ以外は、本体の中で動かす。保存ファイルの種類 ID は、どちらでも同じ。
    /// </summary>
    public static IAudioNode Create(string format, JsonObject settings)
    {
        var key = KeyOf(format, settings);
        var name = settings["name"]?.GetValue<string>() ?? System.IO.Path.GetFileNameWithoutExtension(settings["path"]?.GetValue<string>() ?? "");
        // 確かめていないプラグインは、ブリッジでも読み込まない (別のプロセスでも、利用者の権限で動くので)。ビット数を調べる前に止める
        if (!Trust.IsTrusted(format, settings)) return new BlockedPluginNode(PendingPorts(settings), key, name, PluginBlockReason.Unverified);
        if (BridgedPluginNode.NeedsBridge(settings)) return new BridgedPluginNode(format, settings);
        // 本体の中で読み込むものだけ、落ちたときのために、印を残す (ブリッジの中で落ちても、本体は落ちない)
        if (Blocks.IsBlocked(key)) return new BlockedPluginNode(PendingPorts(settings), key, name);
        using var scope = Guard.Begin(key, name);
        return CreateInProcess(format, settings);
    }

    /// <summary>読み込んでよいプラグインの判定。アプリは、スキャンの結果を入れる。テストでは、すべてを許すものに差し替える。</summary>
    public static PluginTrust Trust { get; set; } = new(System.IO.Path.Combine(AppContext.BaseDirectory, "UserData", "plugintrust.json"));

    /// <summary>VST3 がエディタを持つかの表。アプリは、スキャンの結果を入れる。空なら、すべて不明として扱う。</summary>
    public static PluginEditorTable EditorTable { get; } = new();

    /// <summary>落ちたプラグインの記録 (読み込まないプラグイン)。テストでは、専用の置き場のものに差し替える。</summary>
    public static PluginBlockStore Blocks { get; set; } = new(System.IO.Path.Combine(AppContext.BaseDirectory, "UserData", "pluginblock.json"));

    /// <summary>読み込み中の印。テストでは、専用の置き場のものに差し替える。</summary>
    public static PluginLoadGuard Guard { get; set; } = new(System.IO.Path.Combine(AppContext.BaseDirectory, "UserData"));

    /// <summary>ノードの設定から、<see cref="PluginBlockStore"/> のキー (形式|ファイル|クラス ID) を作る。</summary>
    public static string KeyOf(string format, JsonObject settings) =>
        $"{format}|{settings["path"]?.GetValue<string>() ?? ""}|{settings["classId"]?.GetValue<string>() ?? ""}";

    /// <summary>プロセス内のノードを、必ず本体の中で作る (ブリッジの中で使う)。</summary>
    public static IAudioNode CreateInProcess(string format, JsonObject settings) => format switch
    {
        "VST2" => new Vst2Node(settings),
        "CLAP" => new ClapNode(settings),
        "DX" => new DxNode(settings),
        "LV2" => new Lv2Node(settings),
        _ => new Vst3Node(settings),
    };

    /// <summary>プラグインの形式に合うノードの種類。</summary>
    public static string TypeIdFor(PluginInfo plugin) => plugin.Format switch
    {
        "VST2" => Vst2Node.TypeId,
        "CLAP" => ClapNode.TypeId,
        "DX" => DxNode.TypeId,
        "LV2" => Lv2Node.TypeId,
        _ => Vst3Node.TypeId,
    };

    /// <summary>ノードの種類 ID から、プラグインの形式 (<see cref="Create"/> に渡すもの)。プラグインでなければ null。</summary>
    public static string? FormatOf(string typeId) => typeId switch
    {
        Vst3Node.TypeId => "VST3",
        Vst2Node.TypeId => "VST2",
        ClapNode.TypeId => "CLAP",
        DxNode.TypeId => "DX",
        Lv2Node.TypeId => "LV2",
        _ => null,
    };

    public static bool IsPluginType(string typeId) => typeId is Vst3Node.TypeId or Vst2Node.TypeId or ClapNode.TypeId or DxNode.TypeId or Lv2Node.TypeId;

    /// <summary>
    /// スキャンで見つけたプラグインを足したときに、読み込み中の仮のノードが持つ標準のポート (前回の読み込みで覚えたポートは、まだない)。
    /// ポートからドラッグして足すとき、つなげるプラグインかを、足す前に見分けるのに使う。
    /// </summary>
    public static IReadOnlyList<Tumiki.Core.Graph.PortInfo> DefaultPortsFor(PluginInfo plugin)
    {
        var ports = PendingPorts(CreateSettings(plugin));
        // 仮のポートは、どのプラグインにも MIDI 入力を付ける (読み込めば消える)。ここでは、MIDI を受けないエフェクトを、MIDI の候補に出さない
        return plugin.Kind is PluginKind.Instrument or PluginKind.MidiEffect
            ? ports
            : [.. ports.Where(p => !(p.Kind == Tumiki.Core.Graph.PortKind.Midi && p.Direction == Tumiki.Core.Graph.PortDirection.Input))];
    }

    /// <summary>スキャンで見つけたプラグインから、ノードの設定を作る。</summary>
    public static JsonObject CreateSettings(PluginInfo plugin)
    {
        var settings = new JsonObject
        {
            ["path"] = plugin.Path,
            ["classId"] = plugin.ClassId,
            ["name"] = plugin.Name,
            ["instrument"] = plugin.IsInstrument,
            ["midiIn"] = plugin.Kind is PluginKind.Instrument or PluginKind.MidiEffect,
        };
        // 読み込む前の仮のポートを、音ではなく MIDI の入出力にするため (読み込めば、実際のポートに置き換わる)
        if (plugin.Kind == PluginKind.MidiEffect)
        {
            settings["midiOut"] = true;
            settings["audioIn"] = 0;
            settings["audioOut"] = 0;
        }
        return settings;
    }
}
