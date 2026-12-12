// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using NAudio.Effects;
using Tumiki.Audio.Engine;
using Tumiki.Audio.Nodes;
using Tumiki.Audio.Session;
using Tumiki.Core.Project;
using Tumiki.Plugins;
using Tumiki.Resources;

namespace Tumiki.ViewModels;

/// <summary>選択欄に出す、種類・ノード・パラメータの 1 項目。</summary>
public sealed record PerformanceChoice(string Key, string Label)
{
    public override string ToString() => Label;
}

/// <summary>区画を足すダイアログ。種類を選ぶと、その種類に使えるノード (今のパッチにあるもの) だけが出る。</summary>
public sealed partial class PerformanceAddViewModel : ObservableObject
{
    readonly GraphSession _session;

    public PerformanceAddViewModel(GraphSession session)
    {
        _session = session;
        SelectedKind = Kinds[0];
    }

    public IReadOnlyList<PerformanceChoice> Kinds { get; } =
    [
        new(PerformanceTileKinds.LevelMeter, Strings.PerformanceAdd_KindLevelMeter),
        new(PerformanceTileKinds.Loudness, Strings.PerformanceAdd_KindLoudness),
        new(PerformanceTileKinds.Gain, Strings.PerformanceAdd_KindGain),
        new(PerformanceTileKinds.Parameter, Strings.PerformanceAdd_KindParameter),
        new(PerformanceTileKinds.Mute, Strings.PerformanceAdd_KindMute),
        new(PerformanceTileKinds.Bypass, Strings.PerformanceAdd_KindBypass),
        new(PerformanceTileKinds.Editor, Strings.PerformanceAdd_KindEditor),
    ];

    public IReadOnlyList<PerformanceChoice> Spans { get; } = [new("1", string.Format(Strings.PerformanceAdd_Span, 1)), new("2", string.Format(Strings.PerformanceAdd_Span, 2)), new("3", string.Format(Strings.PerformanceAdd_Span, 3))];

    public ObservableCollection<PerformanceChoice> Nodes { get; } = [];

    public ObservableCollection<PerformanceChoice> Parameters { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NeedsParameter), nameof(Hint))]
    public partial PerformanceChoice SelectedKind { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanAdd))]
    public partial PerformanceChoice? SelectedNode { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanAdd))]
    public partial PerformanceChoice? SelectedParameter { get; set; }

    [ObservableProperty]
    public partial string Title { get; set; } = "";

    [ObservableProperty]
    public partial PerformanceChoice? SelectedSpan { get; set; }

    public bool NeedsParameter => SelectedKind.Key == PerformanceTileKinds.Parameter;

    public bool CanAdd => SelectedNode != null && (!NeedsParameter || SelectedParameter != null);

    public string Hint => SelectedKind.Key switch
    {
        PerformanceTileKinds.Editor => Strings.PerformanceAdd_EditorHelp,
        PerformanceTileKinds.Parameter => Strings.PerformanceAdd_ParameterHelp,
        PerformanceTileKinds.LevelMeter or PerformanceTileKinds.Loudness => Strings.PerformanceAdd_MeterHelp,
        _ => "",
    };

    partial void OnSelectedKindChanged(PerformanceChoice value)
    {
        Nodes.Clear();
        foreach (var model in _session.Graph.Nodes)
        {
            var runtime = _session.GetNode(model.Id);
            if (Accepts(value.Key, model, runtime)) Nodes.Add(new PerformanceChoice(model.Id.ToString(), model.Name));
        }
        SelectedNode = Nodes.FirstOrDefault();
        SelectedSpan ??= Spans[0];
        SelectedSpan = value.Key == PerformanceTileKinds.Editor ? Spans[1] : SelectedSpan; // エディタは、大きいので、既定を 2 列にする
    }

    partial void OnSelectedNodeChanged(PerformanceChoice? value)
    {
        Parameters.Clear();
        SelectedParameter = null;
        if (value == null || !NeedsParameter || !Guid.TryParse(value.Key, out var id)) return;
        switch (_session.GetNode(id))
        {
            case EffectNode effect:
                Parameters.Add(new PerformanceChoice("Mix", EffectLabels.Of("Mix")));
                foreach (var parameter in effect.Parameters.Where(p => !p.IsReadOnly)) Parameters.Add(new PerformanceChoice(parameter.Name, EffectLabels.Of(parameter.Name)));
                break;
            case IPluginNode plugin when plugin.IsLoaded:
                try
                {
                    foreach (var parameter in plugin.GetParameterValues()) Parameters.Add(new PerformanceChoice(parameter.Key, parameter.Name));
                }
                catch
                {
                    // ブリッジが落ちているときなど。空のままにする
                }
                break;
        }
        SelectedParameter = Parameters.FirstOrDefault();
    }

    /// <summary>その種類の区画に使えるノードか。</summary>
    static bool Accepts(string kind, Tumiki.Core.Graph.NodeModel model, IAudioNode? runtime) => kind switch
    {
        PerformanceTileKinds.LevelMeter => model.TypeId == LevelMeterNode.TypeId,
        PerformanceTileKinds.Loudness => model.TypeId == LoudnessMeterNode.TypeId,
        PerformanceTileKinds.Gain => model.TypeId == GainNode.TypeId,
        PerformanceTileKinds.Parameter => runtime is EffectNode || runtime is IPluginNode,
        PerformanceTileKinds.Mute => model.TypeId != CommentNode.TypeId,
        PerformanceTileKinds.Bypass => model.TypeId != CommentNode.TypeId && model.CanBypass,
        PerformanceTileKinds.Editor => runtime is IPluginNode { HasEditor: true },
        _ => false,
    };

    /// <summary>選んだ内容から、区画を作る。</summary>
    public PerformanceTile? ToTile()
    {
        if (!CanAdd || SelectedNode == null || !Guid.TryParse(SelectedNode.Key, out var nodeId)) return null;
        return new PerformanceTile
        {
            Kind = SelectedKind.Key,
            NodeId = nodeId,
            ParameterKey = NeedsParameter ? SelectedParameter?.Key : null,
            Title = string.IsNullOrWhiteSpace(Title) ? null : Title.Trim(),
            Span = int.TryParse(SelectedSpan?.Key, out var span) ? span : 1,
        };
    }
}
