// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using CommunityToolkit.Mvvm.ComponentModel;
using NAudio.Effects;
using Tumiki.Audio.Nodes;
using Tumiki.Core.Project;
using Tumiki.Plugins;
using Tumiki.Resources;

namespace Tumiki.ViewModels;

/// <summary>プラグインのパラメータ、または、エフェクトのノードのつまみ 1 本を、大きなスライダーで操作する。</summary>
public sealed partial class PerformanceParameterTileViewModel(PerformanceViewModel owner, PerformanceTile tile) : PerformanceTileViewModel(owner, tile)
{
    bool _updating;
    long _lastEdit = PerformanceEditGuard.Never;

    public override string KindText => Strings.Performance_KindParameter;

    public double Minimum { get; private set; }

    public double Maximum { get; private set; } = 1;

    /// <summary>段のあるパラメータ (切り替えなど) は、スライダーを段に合わせる。連続なら使わない。</summary>
    public bool IsStepped { get; private set; }

    public double TickFrequency { get; private set; } = 1;

    [ObservableProperty]
    public partial double Value { get; set; }

    [ObservableProperty]
    public partial string Display { get; set; } = "";

    /// <summary>つまみの名前 (題名の下に出す)。</summary>
    [ObservableProperty]
    public partial string ParameterName { get; set; } = "";

    partial void OnValueChanged(double value)
    {
        if (_updating) return;
        _lastEdit = PerformanceEditGuard.Now;
        var key = Tile.ParameterKey;
        if (key == null) return;
        var runtime = Owner.Session.GetNode(Tile.NodeId);
        if (runtime is EffectNode)
        {
            Owner.Session.SetEffectParameter(Tile.NodeId, key, value);
        }
        else if (runtime is IPluginNode plugin)
        {
            try
            {
                plugin.SetParameterValue(key, value);
                Owner.Session.History.MarkModified();
            }
            catch (Exception ex)
            {
                Message = string.Format(Strings.Performance_SetFailed, ex.Message);
            }
        }
    }

    /// <summary>
    /// スライダーの範囲を変える。範囲を先に画面へ知らせてから、値を入れる (逆だと、スライダーが、古い範囲に値を収めて、
    /// その値を書き戻し、つまみを意図せず動かしてしまう)。
    /// </summary>
    void ApplyRange(double minimum, double maximum, bool stepped, double tick)
    {
        if (Minimum == minimum && Maximum == maximum && IsStepped == stepped && TickFrequency == tick) return;
        (Minimum, Maximum, IsStepped, TickFrequency) = (minimum, maximum, stepped, tick);
        OnPropertyChanged(nameof(Minimum));
        OnPropertyChanged(nameof(Maximum));
        OnPropertyChanged(nameof(IsStepped));
        OnPropertyChanged(nameof(TickFrequency));
    }

    void Show(double value, string display, string name)
    {
        _updating = true;
        try
        {
            if (Math.Abs(Value - value) > 1e-9) Value = value;
            Display = display;
            ParameterName = name;
        }
        finally
        {
            _updating = false;
        }
    }

    public override void Poll(bool slow)
    {
        if (!slow) return; // つまみは、遅い更新だけで十分 (プラグインでは、読むたびに通信になることがある)
        var held = PerformanceEditGuard.Now - _lastEdit < PerformanceEditGuard.HoldMilliseconds;
        RefreshTitle();
        if (!CheckAvailable()) return;
        var key = Tile.ParameterKey;
        var runtime = Owner.Session.GetNode(Tile.NodeId);

        if (runtime is EffectNode effect && key != null)
        {
            if (key == "Mix")
            {
                ApplyRange(0, 1, false, 1);
                if (!held) Show(effect.Mix, $"{effect.Mix:0.##}", EffectLabels.Of("Mix"));
            }
            else if (effect.Parameters.FirstOrDefault(p => p.Name == key) is { } parameter)
            {
                ApplyRange(parameter.Minimum, parameter.Maximum, parameter.Kind is EffectParameterKind.Choice or EffectParameterKind.Toggle, 1);
                var text = parameter.Kind == EffectParameterKind.Choice && parameter.Choices is { } choices && (int)Math.Round(parameter.Value) is var i && i >= 0 && i < choices.Count
                    ? choices[i]
                    : parameter.Unit.Length > 0 ? $"{parameter.Value:0.##} {parameter.Unit}" : $"{parameter.Value:0.##}";
                if (!held) Show(parameter.Value, text, EffectLabels.Of(parameter.Name));
            }
            else
            {
                IsAvailable = false;
                Message = string.Format(Strings.Performance_KnobMissing, key);
            }
        }
        else if (runtime is IPluginNode plugin && key != null)
        {
            var values = Owner.ParametersOf(Tile.NodeId, plugin);
            if (values.FirstOrDefault(v => v.Key == key) is { } value)
            {
                ApplyRange(0, 1, value.Steps > 0, value.Steps > 0 ? 1.0 / value.Steps : 1);
                if (!held) Show(value.Value, value.Display, value.Name);
            }
            else if (values.Count > 0)
            {
                IsAvailable = false;
                Message = Strings.Performance_ParameterMissing;
            }
            else if (!plugin.IsLoaded)
            {
                Message = Strings.Performance_PluginLoading;
            }
        }
        else
        {
            IsAvailable = false;
            Message = Strings.Performance_NotParameterNode;
        }
    }
}
