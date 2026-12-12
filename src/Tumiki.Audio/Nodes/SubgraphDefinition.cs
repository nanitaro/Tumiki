// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Tumiki.Core.Graph;
using Tumiki.Core.Project;

namespace Tumiki.Audio.Nodes;

/// <summary>サブグラフの中のグラフで、サブグラフの入力・出力の役をするノードの ID (どのサブグラフでも同じ)。</summary>
public static class SubgraphIds
{
    public static readonly Guid Input = new("00000000-0000-0000-0000-0000000000a1");

    public static readonly Guid Output = new("00000000-0000-0000-0000-0000000000a2");
}

/// <summary>サブグラフの外から見えるポート。</summary>
public sealed record SubgraphPort(string Id, string Name, PortKind Kind);

/// <summary>
/// サブグラフの中身: 外から見える入出力のポートと、中のノード・接続。ノードの設定 (JSON) に、そのまま入れて保存する。
/// 中の接続のうち、SubgraphIds.Input から出るものはサブグラフの入力ポートを、SubgraphIds.Output へ入るものは出力ポートを表す。
/// </summary>
public sealed class SubgraphDefinition
{
    static readonly JsonSerializerOptions s_options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() },
    };

    public List<SubgraphPort> Inputs { get; set; } = [];

    public List<SubgraphPort> Outputs { get; set; } = [];

    public List<NodeDocument> Nodes { get; set; } = [];

    public List<ConnectionModel> Connections { get; set; } = [];

    public static SubgraphDefinition Read(JsonObject settings)
    {
        List<T> Get<T>(string key) => settings[key] is { } node ? JsonSerializer.Deserialize<List<T>>(node.ToJsonString(), s_options) ?? [] : [];
        return new SubgraphDefinition
        {
            Inputs = Get<SubgraphPort>("inputs"),
            Outputs = Get<SubgraphPort>("outputs"),
            Nodes = Get<NodeDocument>("nodes"),
            Connections = Get<ConnectionModel>("connections"),
        };
    }

    public void Write(JsonObject settings)
    {
        settings["inputs"] = JsonSerializer.SerializeToNode(Inputs, s_options);
        settings["outputs"] = JsonSerializer.SerializeToNode(Outputs, s_options);
        settings["nodes"] = JsonSerializer.SerializeToNode(Nodes, s_options);
        settings["connections"] = JsonSerializer.SerializeToNode(Connections, s_options);
    }
}
