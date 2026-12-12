// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Text.Json.Nodes;
using Tumiki.Audio.Engine;
using Tumiki.Core.Graph;
using Tumiki.Audio.Diagnostics;
using Tumiki.Audio.Resources;

namespace Tumiki.Audio.Nodes;

/// <summary>
/// サブグラフ: 複数のノードを 1 つのノードにまとめたもの。中のグラフは、自分専用の実行プランで処理する。
/// 外から見えるポートは、設定に書いた入出力のポート。中のグラフの音と MIDI は、入口と出口のノードを通って出入りする。
/// 音や MIDI のデバイスにつながるノード (入出力のノード) は、中に入れられない。
/// </summary>
public sealed class SubgraphNode : ILatencyNode, IStatefulNode, IConnectionAwareNode, IEngineStopAwareNode, IPanicAwareNode, IMasterAudioAwareNode, IAudioDiagnosticsAwareNode, ILargeMemoryNode
{
    public const string TypeId = "util.subgraph";
    public void SetMasterAudio(RecordingMasterSettings master)
    {
        foreach (var node in _nodes.Values) (node as IMasterAudioAwareNode)?.SetMasterAudio(master);
    }

    public void SetAudioDiagnostics(AudioDiagnostics diagnostics, string name)
    {
        foreach (var (id, node) in _nodes)
            (node as IAudioDiagnosticsAwareNode)?.SetAudioDiagnostics(diagnostics, $"{name} / {_graph.FindNode(id)?.Name}");
    }

    readonly SubgraphDefinition _definition;
    readonly string _json;
    readonly SubgraphInputNode _inputNode;
    readonly SubgraphOutputNode _outputNode;
    readonly GraphModel _graph = new();
    readonly Dictionary<Guid, IAudioNode> _nodes = [];
    readonly object _gate = new();
    RenderPlan? _plan;
    EngineFormat _format;
    bool _prepared;
    IReadOnlySet<string> _parentInputs = new HashSet<string>();
    IReadOnlySet<string> _parentOutputs = new HashSet<string>();
    int _latency;

    public SubgraphNode(JsonObject settings)
    {
        _json = settings.ToJsonString();
        _definition = SubgraphDefinition.Read(settings);
        Ports =
        [
            .. _definition.Inputs.Select(p => p.Kind == PortKind.Audio ? PortInfo.AudioIn(p.Id, p.Name) : PortInfo.MidiIn(p.Id, p.Name)),
            .. _definition.Outputs.Select(p => p.Kind == PortKind.Audio ? PortInfo.AudioOut(p.Id, p.Name) : PortInfo.MidiOut(p.Id, p.Name)),
        ];
        _inputNode = new SubgraphInputNode(_definition.Inputs);
        _outputNode = new SubgraphOutputNode(_definition.Outputs);
        Build();
    }

    public IReadOnlyList<PortInfo> Ports { get; }

    /// <summary>中のノードを作れなかったときなどの説明。なければ null。</summary>
    public string? Error { get; private set; }

    /// <summary>中のノードの数 (入口と出口は数えない)。</summary>
    public int InnerNodeCount => _nodes.Count - 2;

    public int LatencySamples => Volatile.Read(ref _latency);

    public event EventHandler? LatencyChanged;

    void Build()
    {
        var errors = new List<string>();
        AddInner(new NodeModel(SubgraphIds.Input, "sub.input", Strings.Subgraph_Input), _inputNode);
        AddInner(new NodeModel(SubgraphIds.Output, "sub.output", Strings.Subgraph_Output), _outputNode);

        foreach (var doc in _definition.Nodes)
        {
            var type = NodeRegistry.Find(doc.TypeId);
            if (type == null)
            {
                errors.Add(string.Format(Strings.Subgraph_UnknownInner, doc.Name, doc.TypeId));
                continue;
            }
            try
            {
                var model = doc.ToModel();
                var node = type.Create(model.Settings);
                AddInner(model, node);
                if (node is ILatencyNode latency) latency.LatencyChanged += (_, _) => OnInnerLatencyChanged();
            }
            catch (Exception ex)
            {
                errors.Add(string.Format(Strings.Subgraph_InnerFailed, doc.Name, ex.Message));
            }
        }

        foreach (var c in _definition.Connections)
        {
            if (_graph.CanConnect(c) == ConnectionCheck.Ok) _graph.Connect(c);
            else errors.Add(Strings.Subgraph_InnerConnectionFailed);
        }
        Error = errors.Count == 0 ? null : string.Join(" / ", errors);
    }

    void AddInner(NodeModel model, IAudioNode node)
    {
        _graph.AddNode(model);
        _graph.SetPorts(model.Id, node.Ports, node.SupportsBypass);
        if (model.Mode == NodeMode.Bypass && !model.CanBypass) model.Mode = NodeMode.Mute;
        _nodes[model.Id] = node;
    }

    /// <summary>中のノードの遅延が変わったら (プラグインの読み込みなど)、中のプランを作り直して、自分の遅延も知らせる。</summary>
    void OnInnerLatencyChanged()
    {
        BuildPlan();
        LatencyChanged?.Invoke(this, EventArgs.Empty);
    }

    void BuildPlan()
    {
        lock (_gate)
        {
            if (!_prepared) return;
            var plan = RenderPlan.Build(_graph, _nodes, _format);
            Volatile.Write(ref _plan, plan);
            Volatile.Write(ref _latency, plan.MaxLatencySamples);
        }
    }

    public void Prepare(EngineFormat format)
    {
        lock (_gate)
        {
            _format = format;
            _prepared = true;
            foreach (var node in _nodes.Values) node.Prepare(format);
        }
        BuildPlan();
        NotifyInner();
    }

    public void Process(ProcessContext context)
    {
        var plan = Volatile.Read(ref _plan);
        if (plan == null) return;
        _inputNode.Source = context;
        _outputNode.Target = context;
        plan.Process(context.Frames, context.Transport);
    }

    public bool TryApplySettings(JsonObject settings) => settings.ToJsonString() == _json;

    public void CaptureState(JsonObject settings)
    {
        // 中のプラグインなどの状態を、中のノードの設定へ書き出してから、サブグラフの設定として書く
        foreach (var doc in _definition.Nodes)
        {
            if (_nodes.TryGetValue(doc.Id, out var node) && node is IStatefulNode stateful) stateful.CaptureState(doc.Settings);
        }
        _definition.Write(settings);
    }

    public void OnConnectionsChanged(IReadOnlySet<string> connectedInputPorts, IReadOnlySet<string> connectedOutputPorts)
    {
        _parentInputs = connectedInputPorts;
        _parentOutputs = connectedOutputPorts;
        NotifyInner();
    }

    /// <summary>中のプラグインにも、エンジンが止まったことを知らせる (中の音源の声も消すため)。</summary>
    public void OnEngineStopped()
    {
        foreach (var (id, node) in _nodes)
        {
            if (node is not IEngineStopAwareNode aware) continue;
            try
            {
                aware.OnEngineStopped();
            }
            catch (Exception ex)
            {
                Error = $"{_graph.FindNode(id)?.Name}: {ex.Message}";
            }
        }
    }

    /// <summary>パニックを、中のノードへも回す。</summary>
    public void Panic()
    {
        foreach (var (id, node) in _nodes)
        {
            if (node is not IPanicAwareNode aware) continue;
            try
            {
                aware.Panic();
            }
            catch (Exception ex)
            {
                Error = $"{_graph.FindNode(id)?.Name}: {ex.Message}";
            }
        }
    }

    /// <summary>中のノードに、どのポートがつながっているかを知らせる。入口と出口につながるポートは、外側でつながっているときだけ「つながっている」とする。</summary>
    void NotifyInner()
    {
        foreach (var (id, node) in _nodes)
        {
            if (node is not IConnectionAwareNode aware) continue;
            var inputs = _graph.Connections
                .Where(c => c.TargetNodeId == id && (c.SourceNodeId != SubgraphIds.Input || _parentInputs.Contains(c.SourcePortId)))
                .Select(c => c.TargetPortId).ToHashSet();
            var outputs = _graph.Connections
                .Where(c => c.SourceNodeId == id && (c.TargetNodeId != SubgraphIds.Output || _parentOutputs.Contains(c.TargetPortId)))
                .Select(c => c.SourcePortId).ToHashSet();
            try
            {
                aware.OnConnectionsChanged(inputs, outputs);
            }
            catch (Exception ex)
            {
                Error = $"{_graph.FindNode(id)?.Name}: {ex.Message}";
            }
        }
    }

    public void Dispose()
    {
        foreach (var node in _nodes.Values) node.Dispose();
    }
}
