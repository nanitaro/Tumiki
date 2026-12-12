// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Text.Json;
using System.Text.Json.Serialization;
using Tumiki.Core.Devices;
using Tumiki.Core.Graph;

namespace Tumiki.Core.Project;

/// <summary>保存ファイル (.tumiki) の中身。ポートは保存せず、読み込み時にノードの実体から作り直す。</summary>
public sealed class ProjectDocument
{
    public const int CurrentVersion = 1;

    public int Version { get; set; } = CurrentVersion;

    public AudioSettings Audio { get; set; } = new();

    public List<NodeDocument> Nodes { get; set; } = [];

    public List<ConnectionModel> Connections { get; set; } = [];

    /// <summary>
    /// パッチ (グラフ全体の切り替え先)。空ならパッチを使っていない。CurrentPatch 番のパッチの中身は、
    /// 保存するときに Nodes / Connections (今のグラフ) と同じものに更新する。
    /// </summary>
    public List<PatchDocument> Patches { get; set; } = [];

    public int CurrentPatch { get; set; } = -1;

    /// <summary>MIDI のプログラムチェンジでパッチを切り替える設定。</summary>
    public PatchSwitchSettings PatchSwitch { get; set; } = new();

    /// <summary>テンポと拍子。再生の状態 (再生中か、位置) は保存しない。</summary>
    public TransportSettings Transport { get; set; } = new();

    /// <summary>MIDI クロックの送出と追従。</summary>
    public SyncSettings Sync { get; set; } = new();

    /// <summary>外部操作 (MIDI の割り当てと OSC)。項目がない古いファイルは、何も割り当てない。</summary>
    public ControlSettings Control { get; set; } = new();

    /// <summary>パフォーマンス画面の区画。パッチごとではなく、プロジェクト全体で 1 つ。項目がない古いファイルは、区画なし。</summary>
    public PerformanceSettings Performance { get; set; } = new();

    /// <summary>
    /// 汎用エディタの窓の大きさ (キーはノード ID)。パッチごとではなく、プロジェクト全体で 1 つ。
    /// 項目がない古いファイルや、載っていないノードは、パラメータの数に合わせた初期の大きさで開く。
    /// </summary>
    public Dictionary<Guid, EditorWindowSize> GenericEditorSizes { get; set; } = [];

    public static ProjectDocument FromGraph(GraphModel graph, AudioSettings audio) => new()
    {
        Audio = audio,
        Nodes = NodesFrom(graph),
        Connections = graph.Connections.ToList(),
    };

    public static List<NodeDocument> NodesFrom(GraphModel graph) => graph.Nodes.Select(NodeDocument.From).ToList();

    static readonly JsonSerializerOptions s_options = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() },
    };

    public string ToJson() => JsonSerializer.Serialize(this, s_options);

    public static ProjectDocument FromJson(string json)
    {
        var doc = JsonSerializer.Deserialize<ProjectDocument>(json, s_options) ?? throw new InvalidDataException("プロジェクトファイルが空です");
        if (doc.Version > CurrentVersion) throw new InvalidDataException($"新しい版のプロジェクトファイルです (版 {doc.Version})");
        return doc;
    }
}
