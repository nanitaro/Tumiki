// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using CommunityToolkit.Mvvm.ComponentModel;
using Tumiki.Plugins.Control;

namespace Tumiki.ViewModels;

/// <summary>パラメータ一覧の 1 行。スライダーを動かすとプラグインへ送り、プラグイン側の変化は Update で反映する。</summary>
public sealed partial class ParameterRow(ParameterValue source, Action<string, double> send) : ObservableObject
{
    bool _updating;

    public string Key { get; } = source.Key;

    public string Name { get; } = source.Name;

    /// <summary>段の数 (連続なら 0)。</summary>
    public int Steps { get; } = source.Steps;

    /// <summary>段があるパラメータは、スライダーを段に合わせる (1 段の幅)。連続なら使わない (IsStepped が false)。</summary>
    public double TickFrequency => Steps > 0 ? 1.0 / Steps : 1;

    public bool IsStepped => Steps > 0;

    /// <summary>
    /// 一覧を、プラグインの今の値に合わせる。パラメータの並びが変わったら作り直し、同じなら値だけ更新する
    /// (作り直すと、つまんでいるスライダーが外れるため)。
    /// </summary>
    public static void Sync(IList<ParameterRow> rows, IReadOnlyList<ParameterValue> values, Action<string, double> send)
    {
        if (values.Count != rows.Count || values.Where((v, i) => rows[i].Key != v.Key).Any())
        {
            rows.Clear();
            foreach (var v in values) rows.Add(new ParameterRow(v, send));
        }
        else
        {
            for (int i = 0; i < values.Count; i++) rows[i].Update(values[i]);
        }
    }

    [ObservableProperty]
    public partial double Value { get; set; } = source.Value;

    [ObservableProperty]
    public partial string Display { get; set; } = source.Display;

    partial void OnValueChanged(double value)
    {
        if (!_updating) send(Key, value);
    }

    /// <summary>プラグイン側の値を反映する (プラグインへは送り返さない)。</summary>
    public void Update(ParameterValue current)
    {
        _updating = true;
        try
        {
            Value = current.Value;
            Display = current.Display;
        }
        finally
        {
            _updating = false;
        }
    }
}
