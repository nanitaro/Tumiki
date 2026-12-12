// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Text.Json.Nodes;
using Tumiki.Audio.Engine;
using Tumiki.Audio.Nodes;
using Tumiki.Core.Graph;
using Tumiki.Core.Project;
using Tumiki.Audio.Resources;

namespace Tumiki.Audio.Session;

public sealed partial class GraphSession
{
    List<PatchDocument> _patches = [];

    // ---- パッチ ----

    /// <summary>パッチの一覧。空ならパッチを使っていない (今のグラフだけ)。</summary>
    public IReadOnlyList<PatchDocument> Patches => _patches;

    /// <summary>今のグラフがどのパッチか。パッチを使っていなければ -1。</summary>
    public int CurrentPatch { get; private set; } = -1;

    public PatchSwitchSettings PatchSwitch { get; private set; } = new();

    /// <summary>パッチを切り替える MIDI の設定を変える。動いていれば、デバイスを開き直す。</summary>
    public void SetPatchSwitch(PatchSwitchSettings settings)
    {
        PatchSwitch = settings;
        if (IsRunning) Restart();
        else Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>MIDI で頼まれたパッチの番号を取り出す (画面スレッドのタイマーから)。なければ -1。</summary>
    public int TakePatchRequest()
    {
        // 外部操作 (OSC、MIDI の割り当て) からの頼みを先に受ける。なければ、プログラムチェンジの頼み
        var external = Interlocked.Exchange(ref _externalPatch, -1);
        return external >= 0 ? external : _patchTap?.TakeRequest() ?? -1;
    }

    /// <summary>外部操作 (MIDI の割り当て、OSC) の「次のパッチ / 前のパッチ」を、貯まった歩数 (次 = +1、前 = −1 の合計) で取り出す。なければ 0。</summary>
    public int TakePatchSteps() => Interlocked.Exchange(ref _externalPatchSteps, 0);

    /// <summary>今のグラフの中身 (プラグインの状態を含む) をパッチの形にする。</summary>
    PatchDocument Snapshot(string name, string note = "")
    {
        CaptureStates();
        return new PatchDocument
        {
            Name = name,
            Note = note,
            Nodes = ProjectDocument.NodesFrom(Graph),
            Connections = Graph.Connections.ToList(),
        };
    }

    /// <summary>今のグラフの中身を、今のパッチに書き戻す。</summary>
    void StoreCurrentPatch()
    {
        if (CurrentPatch >= 0 && CurrentPatch < _patches.Count) _patches[CurrentPatch] = Snapshot(_patches[CurrentPatch].Name, _patches[CurrentPatch].Note); // 名前とメモは、グラフの中身ではないので、引き継ぐ
    }

    /// <summary>今のグラフを写して、新しいパッチとして加え、それに切り替える。最初の 1 回は、今のグラフもパッチ 1 になる。</summary>
    public int AddPatch(string? name = null)
    {
        if (_patches.Count == 0)
        {
            _patches.Add(Snapshot(string.Format(Strings.Session_PatchName, 1)));
            CurrentPatch = 0;
        }
        else
        {
            StoreCurrentPatch();
        }
        _patches.Add(Snapshot(name ?? string.Format(Strings.Session_PatchName, _patches.Count + 1)));
        CurrentPatch = _patches.Count - 1;
        Changed?.Invoke(this, EventArgs.Empty);
        return CurrentPatch;
    }

    public void RenamePatch(int index, string name)
    {
        if (index < 0 || index >= _patches.Count) return;
        _patches[index].Name = name;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>パッチの、曲ごとのメモを変える。</summary>
    public void SetPatchNote(int index, string note)
    {
        if (index < 0 || index >= _patches.Count) return;
        _patches[index].Note = note;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// 「次のパッチ / 前のパッチ」が端に来たとき、反対の端へ回るかを変える。<see cref="SetPatchSwitch"/> と違って、動作中でもデバイスを開き直さない
    /// (MIDI の入力の設定は変わらないため)。
    /// </summary>
    public void SetPatchWrap(bool wrap)
    {
        if (PatchSwitch.WrapAround == wrap) return;
        PatchSwitch = new PatchSwitchSettings
        {
            Enabled = PatchSwitch.Enabled,
            Device = PatchSwitch.Device,
            Channel = PatchSwitch.Channel,
            FadeMs = PatchSwitch.FadeMs,
            WrapAround = wrap,
        };
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// パッチの順番を入れ替える (from 番目を to 番目へ動かす)。今のグラフは、動かす前に今のパッチへ書き戻す。<see cref="CurrentPatch"/> は、今のパッチに付いて行く。
    /// グラフは作り直さない。MIDI のプログラムチェンジの番号と、外部操作の「パッチの番号」は、並び順で決まるので、対応が変わる。
    /// </summary>
    public void MovePatch(int from, int to)
    {
        if (from < 0 || from >= _patches.Count || to < 0 || to >= _patches.Count || from == to) return;
        StoreCurrentPatch();
        var current = CurrentPatch;
        var moved = _patches[from];
        _patches.RemoveAt(from);
        _patches.Insert(to, moved);
        if (current == from) CurrentPatch = to;
        else if (from < current && to >= current) CurrentPatch = current - 1;
        else if (from > current && to <= current) CurrentPatch = current + 1;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>パッチを消す。今のパッチを消すと、隣のパッチに切り替える。最後の 1 つを消すと、パッチを使わない状態に戻る (グラフは残る)。</summary>
    public IReadOnlyList<string> RemovePatch(int index)
    {
        if (index < 0 || index >= _patches.Count) return [];
        IReadOnlyList<string> warnings = [];
        if (index == CurrentPatch && _patches.Count > 1)
        {
            warnings = SwitchPatch(index == 0 ? 1 : index - 1);
        }
        _patches.RemoveAt(index);
        if (_patches.Count == 0) CurrentPatch = -1;
        else if (CurrentPatch > index) CurrentPatch--;
        Changed?.Invoke(this, EventArgs.Empty);
        return warnings;
    }

    /// <summary>
    /// パッチを切り替える。今のグラフは今のパッチに書き戻してから、切り替え先のグラフに差し替える。
    /// 切り替え先のプラグインを読み込み終えるまでは、今のグラフが鳴り続ける。読み込めなかったものを警告として返す。
    /// </summary>
    public IReadOnlyList<string> SwitchPatch(int index)
    {
        if (index < 0 || index >= _patches.Count || index == CurrentPatch) return [];
        StoreCurrentPatch();
        var warnings = ReplaceGraph(_patches[index].Nodes, _patches[index].Connections);
        CurrentPatch = index;
        // 履歴の操作は前のグラフのノードを指しているので、使えない。今のパッチの番号が変わったので、保存されていない状態にする
        History.Clear();
        History.MarkModified();
        Changed?.Invoke(this, EventArgs.Empty);
        return warnings;
    }

    /// <summary>
    /// グラフを丸ごと差し替える。新しいノードを作って準備し終えてから実行プランを差し替え、古いノードはオーディオスレッドが
    /// 使い終わってから破棄する。デバイスの構成が変わるときだけ、エンジンを開き直す。
    /// </summary>
    IReadOnlyList<string> ReplaceGraph(IEnumerable<NodeDocument> nodeDocuments, IEnumerable<ConnectionModel> connections)
    {
        var documents = nodeDocuments.ToList();
        // 移った先にも、同じノード (同じ ID・種類・設定) があれば、作り直さずに使い回す。比べる前に、今のプラグインの状態を設定へ書き出す
        CaptureStates();
        var reusable = FindReusableNodes(documents);
        var (graph, nodes, warnings) = BuildGraph(documents, connections, reusable);
        var old = _nodes;
        Graph = graph;
        _nodes = nodes;
        OnGraphChanged(devicesMayChange: true); // 接続の通知もここで行われる
        var kept = new HashSet<IAudioNode>(nodes.Values, ReferenceEqualityComparer.Instance);
        foreach (var node in old.Values)
            if (!kept.Contains(node)) Engine.Retire(node); // 使い回したものは、破棄しない
        return warnings;
    }

    /// <summary>
    /// パッチを切り替えるとき、いまのノードのうち、移った先のパッチに「同じ ID・同じ種類・同じ設定 (プラグインの状態を含む)」のものがあれば、
    /// そのインスタンスを返す (使い回す = 読み込み直さず、残響なども途切れない)。位置・名前・モードは、ノードのモデルにあり、パッチごとに違ってよい。
    /// 使い回さないもの: 読み込み中 (<see cref="PendingNode"/>)、サブグラフ (中のノードの状態が、設定に出ないことがあるため)。
    /// </summary>
    Dictionary<Guid, IAudioNode> FindReusableNodes(List<NodeDocument> documents)
    {
        var result = new Dictionary<Guid, IAudioNode>();
        foreach (var document in documents)
        {
            if (!_nodes.TryGetValue(document.Id, out var node) || Graph.FindNode(document.Id) is not { } model) continue;
            if (model.TypeId != document.TypeId || node is PendingNode or SubgraphNode) continue;
            if (!JsonNode.DeepEquals(model.Settings, document.Settings)) continue;
            result[document.Id] = node;
        }
        return result;
    }

    (GraphModel, Dictionary<Guid, IAudioNode>, List<string>) BuildGraph(IEnumerable<NodeDocument> nodeDocuments, IEnumerable<ConnectionModel> connections,
        IReadOnlyDictionary<Guid, IAudioNode>? reusable = null)
    {
        var graph = new GraphModel();
        var nodes = new Dictionary<Guid, IAudioNode>();
        var warnings = new List<string>();
        var documents = nodeDocuments.ToList();
        LimitMasterOutputs(documents, includeExisting: false);
        LimitTempoSources(documents, includeExisting: false);
        foreach (var n in documents)
        {
            // 使い回すノードは、作り直さない (準備もし直さない)。モデルだけ、移った先のものを作って、ポートを合わせる
            if (reusable != null && reusable.TryGetValue(n.Id, out var existing))
            {
                var reusedModel = n.ToModel();
                graph.AddNode(reusedModel);
                SetNodePorts(graph, reusedModel, existing);
                nodes[reusedModel.Id] = existing;
                continue;
            }
            var type = NodeRegistry.Find(n.TypeId);
            if (type == null)
            {
                warnings.Add(string.Format(Strings.Session_UnknownNodeType, n.Name, n.TypeId));
                continue;
            }
            try
            {
                AddNodeTo(graph, nodes, n.ToModel(), type);
            }
            catch (Exception ex)
            {
                warnings.Add(string.Format(Strings.Session_NodeCreateFailed, n.Name, ex.Message));
            }
        }
        foreach (var c in connections)
        {
            var check = graph.CanConnect(c);
            if (check == ConnectionCheck.Ok) graph.Connect(c);
            else warnings.Add(string.Format(Strings.Session_ConnectionRestoreFailed, check));
        }
        return (graph, nodes, warnings);
    }
}
