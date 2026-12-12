// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Text.Json.Nodes;
using Tumiki.Audio.Control;
using Tumiki.Audio.Nodes;
using Tumiki.Core.Graph;
using Tumiki.Core.Project;

namespace Tumiki.Audio.Session;

public sealed partial class GraphSession
{
    // ---- 外部操作 (MIDI の割り当てと OSC) ----

    ExternalControl? _externalControl;
    int _externalPatch = -1;
    int _externalPatchSteps;

    /// <summary>外部操作の窓口 (貯める側。画面スレッドが <see cref="PumpControl"/> で適用する)。</summary>
    public ExternalControl ExternalControl => _externalControl ??= new ExternalControl(ApplyControl);

    /// <summary>外部操作の設定 (MIDI の割り当てと OSC)。</summary>
    public ControlSettings Control { get; private set; } = new();

    /// <summary>
    /// 外部操作の設定を変える。OSC はすぐ受け取りを開き直す。MIDI の割り当てのデバイスが変わって、エンジンが動いていれば、デバイスを開き直す。
    /// </summary>
    public void SetControl(ControlSettings settings)
    {
        var devicesChanged = !ExternalControl.DevicesOf(Control).Select(d => (d.Api, d.Id)).ToHashSet()
            .SetEquals(ExternalControl.DevicesOf(settings).Select(d => (d.Api, d.Id)));
        Control = settings;
        ExternalControl.Configure(settings);
        if (IsRunning && devicesChanged) Restart();
        else Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>外部から届いた操作を、グラフとトランスポートへ反映する。画面スレッドから、短い間隔で呼ぶ。反映した数を返す。</summary>
    public int PumpControl() => ExternalControl.Pump();

    /// <summary>外部操作で、ノードのモードや設定が変わった (画面が、そのノードの表示を直す)。</summary>
    public event EventHandler<Guid>? ControlChangedNode;

    /// <summary>ノードの名前の比べ方: 前後の空白を取り、空白は「_」に読み替え、大文字小文字は区別しない (OSC のアドレスに空白を書けないため)。</summary>
    internal static string NormalizeName(string name) => name.Trim().Replace(' ', '_');

    List<NodeModel> ResolveControlTargets(ControlCommand command)
    {
        if (command.NodeId is { } id) return Graph.FindNode(id) is { } one ? [one] : [];
        if (command.NodeName is not { } name) return [];
        var wanted = NormalizeName(name);
        bool Matches(string candidate) => string.Equals(NormalizeName(candidate), wanted, StringComparison.OrdinalIgnoreCase);
        // 既定名は表示言語で変わるので、既定名のままのノードは、どちらの言語の既定名でも受け付ける (送る側の設定を、言語ごとに変えずに済むように)
        return [.. Graph.Nodes.Where(n => Matches(n.Name) || NodeDefaultNames.IsDefault(n.TypeId, n.Name) && NodeDefaultNames.Of(n.TypeId).Any(Matches))];
    }

    /// <summary>1 つの外部操作を反映する。効いたら true。履歴 (取り消し) には積まないが、変更ありの印は付ける。</summary>
    bool ApplyControl(ControlCommand command)
    {
        // NaN は Math.Clamp を素通りして設定やテンポに残り、JSON に書けずに保存できなくなるので、どの操作でも受け付けない
        if (!double.IsFinite(command.Value)) return false;
        switch (command.Kind)
        {
            case ControlKind.Mute:
            case ControlKind.Bypass:
            {
                var mode = command.Kind == ControlKind.Mute ? NodeMode.Mute : NodeMode.Bypass;
                var changed = false;
                foreach (var model in ResolveControlTargets(command))
                {
                    if (mode == NodeMode.Bypass && !model.CanBypass) continue;
                    var to = command.Value < 0 ? (model.Mode == mode ? NodeMode.Normal : mode) : (command.Value >= 0.5 ? mode : NodeMode.Normal);
                    if (model.Mode == to) continue;
                    SetNodeMode(model.Id, to);
                    ControlChangedNode?.Invoke(this, model.Id);
                    changed = true;
                }
                if (changed) History.MarkModified();
                return changed;
            }
            case ControlKind.Gain:
            {
                var changed = false;
                var db = Math.Round(Math.Clamp(command.Value, -60, 12), 1);
                foreach (var model in ResolveControlTargets(command).Where(n => n.TypeId == GainNode.TypeId))
                {
                    var settings = (JsonObject)model.Settings.DeepClone();
                    settings["gainDb"] = db;
                    UpdateNodeSettings(model.Id, settings);
                    ControlChangedNode?.Invoke(this, model.Id);
                    changed = true;
                }
                if (changed) History.MarkModified();
                return changed;
            }
            case ControlKind.TransportPlay:
            case ControlKind.TransportStop:
            case ControlKind.TransportToggle:
                // 外部の MIDI クロックに追従する設定のときは、クロックが決めるので、触らない
                if (IsClockFollowEnabled) return false;
                Engine.Transport.IsPlaying = command.Kind switch
                {
                    ControlKind.TransportPlay => true,
                    ControlKind.TransportStop => false,
                    _ => !Engine.Transport.IsPlaying,
                };
                return true;
            case ControlKind.Tempo:
                if (IsClockFollowEnabled || IsTempoFromFile) return false;
                Engine.Transport.Tempo = command.Value;
                History.MarkModified();
                return true;
            case ControlKind.Panic:
                Panic();
                return true;
            case ControlKind.Patch:
                Volatile.Write(ref _externalPatch, (int)command.Value);
                return true;
            case ControlKind.PatchNext:
                Interlocked.Add(ref _externalPatchSteps, 1); // 画面スレッドが、まとめて取り出す (貯めるだけ)
                return true;
            case ControlKind.PatchPrevious:
                Interlocked.Add(ref _externalPatchSteps, -1);
                return true;
            default:
                return false;
        }
    }

    /// <summary>パフォーマンス画面の区画の並び (プロジェクトに保存する)。</summary>
    public PerformanceSettings Performance { get; private set; } = new();

    /// <summary>パフォーマンス画面の区画の並びを入れ替える。デバイスには関係しないので、エンジンは触らない。</summary>
    public void SetPerformance(PerformanceSettings settings)
    {
        Performance = settings;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// 画面 (パフォーマンス画面) から、ゲイン・ミュート・バイパスを、外部操作 (MIDI の割り当てや OSC) と同じ道で反映する。
    /// 履歴 (取り消し) には積まず、変更ありの印は付き、<see cref="ControlChangedNode"/> で、メイン画面の設定欄も更新される。
    /// ミュート・バイパスの値は、<see cref="ControlCommand.Toggle"/> で切り替え、0.5 以上で「入れる」、未満で「切る」。ノードがなければ false。
    /// </summary>
    public bool ControlNode(ControlKind kind, Guid nodeId, double value) => ApplyControl(new ControlCommand(kind, NodeId: nodeId, Value: value));

    /// <summary>
    /// 画面 (パフォーマンス画面) から、エフェクトのノードのつまみの値を書く。設定の <c>params</c> (つまみの名前 → 値。「Mix」は <c>mix</c>) を更新する。
    /// 値は、つまみの範囲に収める。読み取り専用のつまみ (メーター)・つまみがない・エフェクトでないノードは、何もせず false。
    /// 履歴には積まず、変更ありの印を付け、<see cref="ControlChangedNode"/> を出す (メイン画面の設定欄が、つまみを読み直す)。
    /// </summary>
    public bool SetEffectParameter(Guid nodeId, string name, double value)
    {
        if (!double.IsFinite(value)) return false; // NaN は Clamp を素通りして、保存できなくなる
        if (Graph.FindNode(nodeId) is not { } model || GetNode(nodeId) is not EffectNode node) return false;
        var settings = (JsonObject)model.Settings.DeepClone();
        if (name == "Mix")
        {
            settings["mix"] = Math.Round(Math.Clamp(value, 0, 1), 3);
        }
        else
        {
            var parameter = node.Parameters.FirstOrDefault(p => p.Name == name);
            if (parameter == null || parameter.IsReadOnly) return false;
            var values = settings["params"] as JsonObject ?? [];
            values[name] = Math.Clamp(value, parameter.Minimum, parameter.Maximum);
            settings["params"] = values;
        }
        UpdateNodeSettings(nodeId, settings);
        History.MarkModified();
        ControlChangedNode?.Invoke(this, nodeId);
        return true;
    }
}
