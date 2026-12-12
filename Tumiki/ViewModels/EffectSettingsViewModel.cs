// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Text.Json.Nodes;
using CommunityToolkit.Mvvm.ComponentModel;
using NAudio.Effects;
using Tumiki.Audio.Nodes;
using Tumiki.Audio.Session;
using Tumiki.Core.Graph;
using Tumiki.Resources;

namespace Tumiki.ViewModels;

/// <summary>エフェクトのつまみ 1 本 (種類ごとに、スライダー / チェック / 選択欄 / メーターで見せる)。</summary>
public sealed partial class EffectParameterViewModel : ObservableObject
{
    readonly Action<EffectParameterViewModel>? _changed;
    bool _loading;

    /// <param name="parameter">NAudio のつまみ。共通の「ドライ / ウェット」は null (名前と範囲は、引数で渡す)。</param>
    public EffectParameterViewModel(string name, EffectParameterKind kind, string unit, double minimum, double maximum, IReadOnlyList<string>? choices,
        double value, Action<EffectParameterViewModel>? changed)
    {
        Name = name;
        Label = EffectLabels.Of(name);
        Kind = kind;
        Unit = unit;
        Minimum = minimum;
        Maximum = maximum;
        Choices = choices ?? [];
        _changed = changed;
        SetFromEffect(value);
    }

    public static EffectParameterViewModel From(EffectParameter p, Action<EffectParameterViewModel> changed) =>
        new(p.Name, p.Kind, p.Unit, p.Minimum, p.Maximum, p.Choices, p.Value, p.IsReadOnly ? null : changed);

    /// <summary>つまみの本来の名前 (英語。保存ファイルのキー)。</summary>
    public string Name { get; }

    /// <summary>画面に出す名前。</summary>
    public string Label { get; }

    public EffectParameterKind Kind { get; }

    public string Unit { get; }

    public double Minimum { get; }

    public double Maximum { get; }

    /// <summary>操作の刻み。周波数・割合・音量・時間で、使いやすい単位に揃える。</summary>
    public double Step => Unit switch
    {
        "Hz" => Maximum >= 100 ? 1 : 0.01,
        "%" => 1,
        "dB" => 0.1,
        "ms" => Maximum >= 10 ? 0.1 : 0.01,
        _ => Maximum - Minimum >= 100 ? 1 : Maximum - Minimum >= 10 ? 0.1 : 0.01,
    };

    public IReadOnlyList<string> Choices { get; }

    public bool IsContinuous => Kind == EffectParameterKind.Continuous;

    public bool IsToggle => Kind == EffectParameterKind.Toggle;

    public bool IsChoice => Kind == EffectParameterKind.Choice;

    public bool IsMeter => Kind == EffectParameterKind.Meter;

    /// <summary>名前と値の行を出すか (チェックは、チェックの横に名前が出るので、出さない)。</summary>
    public bool ShowHeader => Kind != EffectParameterKind.Toggle;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DisplayText), nameof(BoolValue), nameof(ChoiceIndex))]
    public partial double Value { get; set; }

    /// <summary>値の文字 (単位つき。選択欄は選んだ項目、チェックはオン / オフ)。</summary>
    public string DisplayText => Kind switch
    {
        EffectParameterKind.Toggle => BoolValue ? Strings.Common_On : Strings.Common_Off,
        EffectParameterKind.Choice => ChoiceIndex >= 0 && ChoiceIndex < Choices.Count ? Choices[ChoiceIndex] : "",
        _ => Unit.Length > 0 ? $"{Format(Value)} {Unit}" : Format(Value),
    };

    public bool BoolValue
    {
        get => Value >= 0.5;
        set => Value = value ? 1 : 0;
    }

    public int ChoiceIndex
    {
        get => (int)Math.Round(Value);
        set => Value = value;
    }

    static string Format(double v) => v.ToString("0.###");

    partial void OnValueChanged(double value)
    {
        if (!_loading) _changed?.Invoke(this);
    }

    /// <summary>エフェクト側の値を、画面へ写す (変更の通知は出さない。メーターの更新や、最初の読み込み)。</summary>
    public void SetFromEffect(double value)
    {
        _loading = true;
        try { Value = value; }
        finally { _loading = false; }
    }
}

/// <summary>
/// エフェクトのノードの設定欄 (1 つで、すべてのエフェクトを賄う)。つまみの一覧を、エフェクト自身から作る。
/// 動かすと、設定の <c>params</c> (つまみの名前 → 値) と <c>mix</c> へ、1 回の <c>Commit</c> で書く (履歴に積む。続けて動かした分は、まとめられる)。
/// </summary>
public sealed class EffectSettingsViewModel : NodeSettingsViewModel
{
    const string MixName = "Mix";
    readonly GraphSession _session;
    readonly EffectParameterViewModel _mix;

    public EffectSettingsViewModel(GraphSession session, NodeModel model, Action<Guid> onUpdated, EffectNode node) : base(session, model, onUpdated)
    {
        _session = session;
        Title = EffectCatalog.Find(model.TypeId)?.DisplayName ?? model.Name;
        _mix = new EffectParameterViewModel(MixName, EffectParameterKind.Continuous, "", 0, 1, null, node.Mix, OnRowChanged);
        Rows = [_mix, .. node.Parameters.Select(p => EffectParameterViewModel.From(p, OnRowChanged))];
    }

    public string Title { get; }

    public IReadOnlyList<EffectParameterViewModel> Rows { get; }

    void OnRowChanged(EffectParameterViewModel row)
    {
        Commit(settings =>
        {
            if (row.Name == MixName)
            {
                settings["mix"] = row.Value;
                return;
            }
            var values = settings["params"] as JsonObject ?? [];
            values[row.Name] = row.Value;
            settings["params"] = values;
        });
    }

    /// <summary>メーター (ゲインリダクションなど) を、いまの値に更新する。ほかのつまみは、触らない (動かしている最中の値を、戻さないため)。</summary>
    public override void Refresh()
    {
        if (_session.GetNode(Model.Id) is not EffectNode node) return;
        foreach (var row in Rows.Where(r => r.IsMeter))
        {
            var parameter = node.Parameters.FirstOrDefault(p => p.Name == row.Name);
            if (parameter != null) row.SetFromEffect(parameter.Value);
        }
    }
}
