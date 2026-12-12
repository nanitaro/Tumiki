// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Globalization;
using System.Text.Json.Nodes;
using Tumiki.Audio.Resources;
using Tumiki.Core.Project;

namespace Tumiki.Audio.Nodes;

/// <summary>
/// 内蔵ノードの既定名 (「ゲイン」/「Gain」など) を、表示言語に合わせる。
/// ノードの名前は、足したときの言語の文字のまま保存されるので、別の言語で開くと、前の言語の名前が残ってしまう。
/// そこで、開くときに、どちらかの言語の既定名と同じ名前だけを、今の言語の既定名に置き換える。それ以外は利用者が付けた名前なので、変えない。
/// 開くときの 1 回だけ行う (動作中に行うと、利用者が打った名前まで、取り消しやパッチの切り替えで変わってしまう)。
/// </summary>
public static class NodeDefaultNames
{
    static readonly CultureInfo[] s_cultures = [CultureInfo.GetCultureInfo("ja"), CultureInfo.GetCultureInfo("en")];

    /// <summary>入れ子のサブグラフをたどる深さの上限 (細工したファイルで、深く潜らないように)。</summary>
    const int MaxDepth = 32;

    /// <summary>その種類の既定名 (日本語と英語)。プラグインと、知らない種類は空。</summary>
    public static IReadOnlyList<string> Of(string typeId) => NodeRegistry.Find(typeId)?.NameKey is { } key ? Both(key) : [];

    /// <summary>その種類の既定名か (どちらの言語でも)。</summary>
    public static bool IsDefault(string typeId, string name) => Of(typeId).Contains(name);

    /// <summary>既定名なら、指定した言語 (省略すると今の表示言語) の既定名を返す。それ以外の名前は、そのまま返す。</summary>
    public static string Localize(string typeId, string name, CultureInfo? culture = null) =>
        NodeRegistry.Find(typeId)?.NameKey is { } key && Both(key).Contains(name) ? Text(key, culture) : name;

    /// <summary>ドキュメントの中の既定名を、その場で置き換える (今のグラフ、全パッチ、サブグラフの中)。</summary>
    public static void LocalizeDocument(ProjectDocument document, CultureInfo? culture = null)
    {
        foreach (var node in document.Nodes.Concat(document.Patches.SelectMany(p => p.Nodes)))
        {
            node.Name = Localize(node.TypeId, node.Name, culture);
            if (node.TypeId == SubgraphNode.TypeId) LocalizeSubgraph(node.Settings, culture, 0, out _);
        }
    }

    /// <summary>
    /// サブグラフの中のノードの名前と、外から見えるポートの名前を置き換える。ポートの名前は「中のノードの名前: ポートの名前」の形で保存されている。
    /// 入れ子のサブグラフのポート名は、外側のポート名の後ろ半分にもなるので、変わったポートの (ID → 前の名前と新しい名前) も返す。戻り値は、何か変えたか。
    /// </summary>
    static bool LocalizeSubgraph(JsonObject settings, CultureInfo? culture, int depth, out Dictionary<string, (string Old, string New)> renamedPorts)
    {
        var renamed = renamedPorts = [];
        if (depth >= MaxDepth) return false;
        try
        {
            var definition = SubgraphDefinition.Read(settings);
            var changed = false;
            var inner = new Dictionary<Guid, (NodeDocument Node, string OldName, Dictionary<string, (string Old, string New)> Ports)>();
            foreach (var node in definition.Nodes)
            {
                var oldName = node.Name;
                node.Name = Localize(node.TypeId, oldName, culture);
                Dictionary<string, (string Old, string New)> ports = [];
                if (node.TypeId == SubgraphNode.TypeId) changed |= LocalizeSubgraph(node.Settings, culture, depth + 1, out ports);
                changed |= node.Name != oldName;
                inner[node.Id] = (node, oldName, ports);
            }

            string PortName(SubgraphPort port, Guid nodeId, string innerPortId)
            {
                if (!inner.TryGetValue(nodeId, out var item) || !port.Name.StartsWith(item.OldName + ": ", StringComparison.Ordinal)) return port.Name;
                var rest = port.Name[(item.OldName.Length + 2)..];
                if (item.Ports.TryGetValue(innerPortId, out var innerPort) && rest == innerPort.Old) rest = innerPort.New;
                // 内蔵ノードのうち、ポートの名前に訳があるのは、鍵盤の振り分けの「低」「高」だけ
                var key = item.Node.TypeId == MidiSplitNode.TypeId ? innerPortId switch { "low" => "Split_Low", "high" => "Split_High", _ => null } : null;
                if (key != null && Both(key).Contains(rest)) rest = Text(key, culture);
                return $"{item.Node.Name}: {rest}";
            }

            void RenamePorts(List<SubgraphPort> ports, bool isInput)
            {
                for (var i = 0; i < ports.Count; i++)
                {
                    var port = ports[i];
                    var link = definition.Connections.FirstOrDefault(c => isInput
                        ? c.SourceNodeId == SubgraphIds.Input && c.SourcePortId == port.Id
                        : c.TargetNodeId == SubgraphIds.Output && c.TargetPortId == port.Id);
                    if (link == null) continue;
                    var name = isInput ? PortName(port, link.TargetNodeId, link.TargetPortId) : PortName(port, link.SourceNodeId, link.SourcePortId);
                    if (name == port.Name) continue;
                    renamed[port.Id] = (port.Name, name);
                    ports[i] = port with { Name = name };
                    changed = true;
                }
            }
            RenamePorts(definition.Inputs, isInput: true);
            RenamePorts(definition.Outputs, isInput: false);

            if (changed) definition.Write(settings);
            return changed;
        }
        catch (Exception)
        {
            // 壊れた中身には触らない (書き戻すのは最後なので、途中までの変更は残らない)。理由は、ノードを作るときに警告として出る
            renamedPorts = [];
            return false;
        }
    }

    static IReadOnlyList<string> Both(string key) => [.. s_cultures.Select(c => Text(key, c))];

    static string Text(string key, CultureInfo? culture) => Strings.ResourceManager.GetString(key, culture)!;
}
