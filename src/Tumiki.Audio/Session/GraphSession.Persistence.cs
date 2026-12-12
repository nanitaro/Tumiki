// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using Tumiki.Audio.Engine;
using Tumiki.Audio.Nodes;
using Tumiki.Core.Project;

namespace Tumiki.Audio.Session;

public sealed partial class GraphSession
{
    // ---- 保存と読み込み ----

    /// <summary>プラグインの状態など、ノードの中にある状態を設定へ書き出す。</summary>
    void CaptureStates()
    {
        foreach (var (id, node) in _nodes)
        {
            if (node is IStatefulNode stateful && Graph.FindNode(id) is { } model) stateful.CaptureState(model.Settings);
        }
    }

    public ProjectDocument Save()
    {
        StoreCurrentPatch();
        CaptureStates();
        var document = ProjectDocument.FromGraph(Graph, Settings);
        document.Patches = [.. _patches];
        document.CurrentPatch = CurrentPatch;
        document.PatchSwitch = PatchSwitch;
        document.Sync = Sync;
        document.Control = Control;
        document.Performance = Performance;
        document.GenericEditorSizes = LiveGenericEditorSizes();
        var transport = Engine.Transport;
        document.Transport = new() { Tempo = transport.Tempo, TimeSigNumerator = transport.TimeSigNumerator, TimeSigDenominator = transport.TimeSigDenominator };
        return document;
    }

    /// <summary>プロジェクトを読み込む。読み込めなかったノードや接続を警告として返す。</summary>
    public IReadOnlyList<string> Load(ProjectDocument document)
    {
        // 既定名のままの内蔵ノードは、今の表示言語の名前にする (保存した名前は、作ったときの言語のまま)
        NodeDefaultNames.LocalizeDocument(document);
        var wasRunning = IsRunning;
        StopCore();
        foreach (var node in _nodes.Values) node.Dispose();
        _nodes.Clear();
        Settings = document.Audio;
        PatchSwitch = document.PatchSwitch ?? new();
        Sync = document.Sync ?? new();
        Control = document.Control ?? new();
        Performance = document.Performance ?? new();
        _genericEditorSizes.Clear();
        foreach (var (id, size) in document.GenericEditorSizes ?? [])
            if (size is { IsValid: true }) _genericEditorSizes[id] = new() { Width = size.Width, Height = size.Height };
        ExternalControl.Configure(Control);
        var savedTransport = document.Transport ?? new();
        Engine.Transport.Tempo = savedTransport.Tempo;
        Engine.Transport.TimeSigNumerator = savedTransport.TimeSigNumerator;
        Engine.Transport.TimeSigDenominator = savedTransport.TimeSigDenominator;
        _patches = [.. document.Patches];
        CurrentPatch = document.CurrentPatch >= 0 && document.CurrentPatch < _patches.Count ? document.CurrentPatch : (_patches.Count > 0 ? 0 : -1);

        var (graph, nodes, warnings) = BuildGraph(document.Nodes, document.Connections);
        Graph = graph;
        _nodes = nodes;
        // 前のグラフの MIDI ファイル再生ノード (破棄済み) を、テンポの元として指したままにしない
        RefreshTempoSource();
        NotifyConnections();
        History.Clear();

        if (wasRunning) Start();
        // 前のグラフのノードが持っていたメモリを、OS へ返す (動作中でも行う)
        Engine.ReclaimMemoryNow();
        Changed?.Invoke(this, EventArgs.Empty);
        return warnings;
    }

    public void New()
    {
        Load(new ProjectDocument { Audio = Settings });
    }

    // ---- 汎用エディタの窓の大きさ (ノードごと。プロジェクトに保存する) ----

    readonly Dictionary<Guid, EditorWindowSize> _genericEditorSizes = [];

    public IReadOnlyDictionary<Guid, EditorWindowSize> GenericEditorSizes => _genericEditorSizes;

    /// <summary>覚えている汎用エディタの窓の大きさ。なければ null (パラメータの数に合わせた初期の大きさで開く)。</summary>
    public EditorWindowSize? GetGenericEditorSize(Guid nodeId) => _genericEditorSizes.GetValueOrDefault(nodeId);

    /// <summary>
    /// 汎用エディタの窓の大きさを覚える。取り消しの履歴には積まないが、保存しないと失われるので、変わったときだけ変更ありにする。
    /// 使えない値 (NaN・0 以下) は捨てる。
    /// </summary>
    public void SetGenericEditorSize(Guid nodeId, double width, double height)
    {
        var size = new EditorWindowSize { Width = width, Height = height };
        if (!size.IsValid) return;
        if (_genericEditorSizes.TryGetValue(nodeId, out var old) && old.Width == width && old.Height == height) return;
        _genericEditorSizes[nodeId] = size;
        History.MarkModified();
    }

    /// <summary>保存する大きさ。今のグラフにも、どのパッチにもないノード (消したもの) の分は、溜め込まないよう落とす。</summary>
    Dictionary<Guid, EditorWindowSize> LiveGenericEditorSizes()
    {
        var ids = Graph.Nodes.Select(n => n.Id).ToHashSet();
        foreach (var patch in _patches) ids.UnionWith(patch.Nodes.Select(n => n.Id));
        return _genericEditorSizes.Where(p => ids.Contains(p.Key)).ToDictionary(p => p.Key, p => p.Value);
    }
}
