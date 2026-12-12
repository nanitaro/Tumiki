// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Tumiki.Core.Graph;

namespace Tumiki.Plugins;

/// <summary>
/// ノードのポートの構成を、保存ファイルの設定に書いておく。プラグインを読み込めなかったときも、前回と同じポートを保って、
/// 接続が消えないようにするため。
/// </summary>
internal static class PortCache
{
    static readonly JsonSerializerOptions s_options = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, Converters = { new JsonStringEnumConverter() } };

    public static IReadOnlyList<PortInfo>? Read(JsonObject settings)
    {
        try { return settings["ports"]?.Deserialize<List<PortInfo>>(s_options); }
        catch (JsonException) { return null; }
    }

    public static void Write(JsonObject settings, IReadOnlyList<PortInfo> ports) =>
        settings["ports"] = JsonSerializer.SerializeToNode(ports, s_options);
}
