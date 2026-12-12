// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Tumiki.Core.Graph;

namespace Tumiki.Core.Project;

public sealed class NodeDocument
{
    public Guid Id { get; set; }

    public string TypeId { get; set; } = "";

    public string Name { get; set; } = "";

    public double X { get; set; }

    public double Y { get; set; }

    public JsonObject Settings { get; set; } = [];

    /// <summary>バイパス / ミュート。通常のノードは書かない (古いファイルと同じ中身になる)。</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public NodeMode Mode { get; set; }

    /// <summary>ノードを書き出す (設定は写しを取る)。</summary>
    public static NodeDocument From(NodeModel n) => new()
    {
        Id = n.Id,
        TypeId = n.TypeId,
        Name = n.Name,
        X = n.X,
        Y = n.Y,
        Settings = (JsonObject)n.Settings.DeepClone(),
        Mode = n.Mode,
    };

    /// <summary>書き出したノードから、同じ ID のノードを作る (ポートは、ノードの実体を作ってから設定する)。</summary>
    public NodeModel ToModel() => new(Id, TypeId, Name, (JsonObject)Settings.DeepClone()) { X = X, Y = Y, Mode = Mode };
}
