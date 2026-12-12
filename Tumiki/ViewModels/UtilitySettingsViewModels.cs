// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using CommunityToolkit.Mvvm.ComponentModel;
using Tumiki.Audio.Nodes;
using Tumiki.Audio.Session;
using Tumiki.Core.Graph;
using Tumiki.Resources;

namespace Tumiki.ViewModels;

public sealed partial class GainSettingsViewModel : NodeSettingsViewModel
{
    public GainSettingsViewModel(GraphSession session, NodeModel model, Action<Guid> onUpdated) : base(session, model, onUpdated)
    {
        Load(() =>
        {
            Channels = NodeSettings.GetInt(Current, "channels", 2);
            GainDb = NodeSettings.GetDouble(Current, "gainDb", 0);
        });
    }

    [ObservableProperty]
    public partial int Channels { get; set; }

    [ObservableProperty]
    public partial double GainDb { get; set; }

    partial void OnChannelsChanged(int value) => Commit(s => s["channels"] = Math.Clamp(value, 1, 32));

    partial void OnGainDbChanged(double value) => Commit(s => s["gainDb"] = Math.Round(value, 1));
}

public sealed partial class TestToneSettingsViewModel : NodeSettingsViewModel
{
    public TestToneSettingsViewModel(GraphSession session, NodeModel model, Action<Guid> onUpdated) : base(session, model, onUpdated)
    {
        Load(() =>
        {
            Channels = NodeSettings.GetInt(Current, "channels", 2);
            Frequency = NodeSettings.GetDouble(Current, "frequency", 440);
            LevelDb = NodeSettings.GetDouble(Current, "levelDb", -18);
        });
    }

    [ObservableProperty]
    public partial int Channels { get; set; }

    [ObservableProperty]
    public partial double Frequency { get; set; }

    [ObservableProperty]
    public partial double LevelDb { get; set; }

    partial void OnChannelsChanged(int value) => Commit(s => s["channels"] = Math.Clamp(value, 1, 32));

    partial void OnFrequencyChanged(double value) => Commit(s => s["frequency"] = Math.Round(value, 1));

    partial void OnLevelDbChanged(double value) => Commit(s => s["levelDb"] = Math.Round(value, 1));
}

public sealed partial class MixerSettingsViewModel : NodeSettingsViewModel
{
    public MixerSettingsViewModel(GraphSession session, NodeModel model, Action<Guid> onUpdated) : base(session, model, onUpdated)
    {
        Load(() =>
        {
            Inputs = NodeSettings.GetInt(Current, "inputs", 4);
            Channels = NodeSettings.GetInt(Current, "channels", 2);
            GainDb = NodeSettings.GetDouble(Current, "gainDb", 0);
        });
    }

    [ObservableProperty]
    public partial int Inputs { get; set; }

    [ObservableProperty]
    public partial int Channels { get; set; }

    [ObservableProperty]
    public partial double GainDb { get; set; }

    partial void OnInputsChanged(int value) => Commit(s => s["inputs"] = Math.Clamp(value, 1, 16));

    partial void OnChannelsChanged(int value) => Commit(s => s["channels"] = Math.Clamp(value, 1, 8));

    partial void OnGainDbChanged(double value) => Commit(s => s["gainDb"] = Math.Round(value, 1));
}

/// <summary>タイミング調整の設定。遅れは ms とサンプルのどちらでも指定でき、もう一方の単位での値を換算して見せる。</summary>
public sealed partial class DelaySettingsViewModel : NodeSettingsViewModel
{
    readonly GraphSession _session;

    public DelaySettingsViewModel(GraphSession session, NodeModel model, Action<Guid> onUpdated) : base(session, model, onUpdated)
    {
        _session = session;
        Load(() =>
        {
            Channels = NodeSettings.GetInt(Current, "channels", 2);
            MidiPorts = NodeSettings.GetInt(Current, "midiPorts", 1);
            UnitIsMs = DelayNode.IsMs(Current);
            DelayMs = NodeSettings.GetDouble(Current, "delayMs", 0);
            DelaySamples = NodeSettings.GetInt(Current, "delaySamples", 0);
        });
    }

    /// <summary>換算に使うサンプルレート (動作中は実際のレート、止まっていればオーディオ設定のレート)。</summary>
    int SampleRate => _session.IsRunning ? _session.Format.SampleRate : _session.Settings.SampleRate;

    public double MaxMs => DelayNode.MaxSeconds * 1000;

    public int MaxSamples => (int)(DelayNode.MaxSeconds * SampleRate);

    [ObservableProperty]
    public partial int Channels { get; set; }

    [ObservableProperty]
    public partial int MidiPorts { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(UnitIsSamples), nameof(ConversionText))]
    public partial bool UnitIsMs { get; set; }

    /// <summary>ラジオボタン用 (UnitIsMs の裏返し)。</summary>
    public bool UnitIsSamples
    {
        get => !UnitIsMs;
        set => UnitIsMs = !value;
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ConversionText))]
    public partial double DelayMs { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ConversionText))]
    public partial int DelaySamples { get; set; }

    /// <summary>もう一方の単位での値 (上限で切ったあとの、実際の遅れ)。</summary>
    public string ConversionText
    {
        get
        {
            var rate = SampleRate;
            var samples = DelayNode.ResolveSamples(Current, rate);
            var khz = $"{rate / 1000.0:0.###} kHz";
            return UnitIsMs ? string.Format(Strings.Settings_Delay_ConversionMs, samples, khz) : $"= {samples * 1000.0 / rate:F2} ms ({khz})";
        }
    }

    partial void OnChannelsChanged(int value) => Commit(s => s["channels"] = Math.Clamp(value, 1, 32));

    partial void OnMidiPortsChanged(int value) => Commit(s => s["midiPorts"] = Math.Clamp(value, 0, DelayNode.MaxMidiPorts));

    partial void OnUnitIsMsChanged(bool value)
    {
        if (IsLoading) return;
        // 同じ遅れのまま単位だけが変わるよう、切り替え先の値を、今の遅れから換算して入れる (取り消し 1 回で戻るよう、1 回で書く)
        var samples = DelayNode.ResolveSamples(Current, SampleRate);
        var ms = Math.Round(samples * 1000.0 / SampleRate, 3);
        Load(() =>
        {
            if (value) DelayMs = ms;
            else DelaySamples = samples;
        });
        Commit(s =>
        {
            s["unit"] = value ? DelayNode.UnitMs : DelayNode.UnitSamples;
            if (value) s["delayMs"] = ms;
            else s["delaySamples"] = samples;
        });
    }

    partial void OnDelayMsChanged(double value) => Commit(s => s["delayMs"] = Math.Round(Math.Clamp(value, 0, MaxMs), 3));

    partial void OnDelaySamplesChanged(int value) => Commit(s => s["delaySamples"] = Math.Clamp(value, 0, MaxSamples));

    /// <summary>サンプルレートが変わったときのために、上限と換算を出し直す。</summary>
    public override void Refresh()
    {
        OnPropertyChanged(nameof(MaxSamples));
        OnPropertyChanged(nameof(ConversionText));
    }
}
