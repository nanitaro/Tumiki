// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Text.Json.Nodes;

namespace Tumiki.Core.Graph;

/// <summary>グラフ上のノード。ポートはノードの実体 (ランタイム) が決めて設定する。</summary>
public sealed class NodeModel
{
    public NodeModel(Guid id, string typeId, string name, JsonObject? settings = null)
    {
        Id = id;
        TypeId = typeId;
        Name = name;
        Settings = settings ?? [];
    }

    public Guid Id { get; }

    /// <summary>ノードの種類 (例: "audio.output")。</summary>
    public string TypeId { get; }

    public string Name { get; set; }

    /// <summary>キャンバス上の位置。</summary>
    public double X { get; set; }

    public double Y { get; set; }

    /// <summary>ノードの種類ごとの設定。保存ファイルにそのまま書き出す。</summary>
    public JsonObject Settings { get; set; }

    int _mode;

    /// <summary>通常 / バイパス / ミュート。画面スレッドが書き、オーディオスレッドが毎ブロック読む (プランを作り直さずに効かせるため)。</summary>
    public NodeMode Mode
    {
        get => (NodeMode)Volatile.Read(ref _mode);
        set => Volatile.Write(ref _mode, (int)value);
    }

    public IReadOnlyList<PortInfo> Ports { get; internal set; } = [];

    internal bool SupportsBypass { get; set; } = true;

    /// <summary>処理を省略して渡せる、同種の入出力がある。音源プラグインは対象外。</summary>
    public bool CanBypass => SupportsBypass && Inputs.Any(input => Outputs.Any(output => output.Kind == input.Kind));

    public PortInfo? FindPort(string portId) => Ports.FirstOrDefault(p => p.Id == portId);

    public IEnumerable<PortInfo> Inputs => Ports.Where(p => p.Direction == PortDirection.Input);

    public IEnumerable<PortInfo> Outputs => Ports.Where(p => p.Direction == PortDirection.Output);
}
