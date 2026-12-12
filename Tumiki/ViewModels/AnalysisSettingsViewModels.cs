// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using Tumiki.Audio.Nodes;
using Tumiki.Audio.Session;
using Tumiki.Core.Graph;
using Tumiki.Resources;

namespace Tumiki.ViewModels;

public sealed partial class LevelMeterSettingsViewModel : NodeSettingsViewModel
{
    readonly GraphSession _session;
    LevelMeterNode? _node;

    public LevelMeterSettingsViewModel(GraphSession session, NodeModel model, Action<Guid> onUpdated, LevelMeterNode node) : base(session, model, onUpdated)
    {
        _session = session;
        _node = node;
        ResetMeters(node.Channels);
        Load(() => Channels = NodeSettings.GetInt(Current, "channels", 2));
    }

    public ObservableCollection<LevelMeterChannelViewModel> Meters { get; } = [];

    void ResetMeters(int count)
    {
        Meters.Clear();
        for (int c = 0; c < count; c++) Meters.Add(new(c + 1));
    }

    [ObservableProperty]
    public partial int Channels { get; set; }

    /// <summary>チャンネルごとのピーク (dBFS)。画面を更新するたびに読み直し、少しずつ下げて表示する。</summary>
    [ObservableProperty]
    public partial string Levels { get; set; } = "";

    partial void OnChannelsChanged(int value) => Commit(s => s["channels"] = Math.Clamp(value, 1, 8));

    public override void Refresh()
    {
        var node = _session.GetNode(Model.Id) as LevelMeterNode;
        if (!ReferenceEquals(node, _node))
        {
            _node = node;
            ResetMeters(node?.Channels ?? 0);
        }
        for (int c = 0; c < Meters.Count; c++) Meters[c].Update(node!.TakePeak(c));
        Levels = string.Join(Environment.NewLine, Meters.Select(m => $"{m.Channel}: {m.LevelText}"));
    }
}

/// <summary>アナライザーの 1 回分の絵。座標は 0〜1 (左上が 0)。</summary>
public sealed record AnalyzerFrame(bool IsSpectrum, int SampleRate, System.Windows.Point[] Line, System.Windows.Point[]? Peak);

/// <summary>アナライザーの設定欄。表示の部品 (AnalyzerView) が、表示している間だけ NextFrame を呼んで描く。</summary>
public sealed partial class AnalyzerSettingsViewModel : NodeSettingsViewModel
{
    /// <summary>スペクトラムの横の列の数 (対数の周波数軸)。</summary>
    const int Columns = 256;

    /// <summary>スペクトラムの下端 (dBFS)。</summary>
    public const double FloorDb = -90;

    readonly GraphSession _session;
    SpectrumCalculator? _calculator;
    // スペクトラムと波形では要る長さが違うので、置き場を分ける (共有すると、波形からスペクトラムに戻したときに、
    // 波形の長さの配列のまま FFT の長さだけ読んで、範囲外で落ちた)
    float[] _spectrumSamples = [];
    float[] _scopeSamples = [];
    float[] _magnitudes = [];
    readonly float[] _columns = new float[Columns];
    readonly float[] _smoothed = new float[Columns];
    readonly float[] _peaks = new float[Columns];
    readonly System.Windows.Point[] _line = new System.Windows.Point[Columns];
    readonly System.Windows.Point[] _peakLine = new System.Windows.Point[Columns];
    System.Windows.Point[] _scopeLine = [];
    AnalyzerNode? _lastNode;
    long _lastWritten = -1;
    AnalyzerChannel _lastChannel;
    bool _lastSpectrum, _spectrumSettled;
    int _lastFftSize, _lastSampleRate;
    double _lastScopeMs;
    AnalyzerFrame? _frame;

    public AnalyzerSettingsViewModel(GraphSession session, NodeModel model, Action<Guid> onUpdated) : base(session, model, onUpdated)
    {
        _session = session;
        Array.Fill(_smoothed, (float)FloorDb);
        Array.Fill(_peaks, (float)FloorDb);
        Load(() =>
        {
            SelectedView = ViewChoices.FirstOrDefault(v => v.Api == (Current["view"]?.GetValue<string>() ?? "spectrum")) ?? ViewChoices[0];
            SelectedChannel = ChannelChoices.FirstOrDefault(c => c.Api.ToString() == (Current["channel"]?.GetValue<string>() ?? "Mix")) ?? ChannelChoices[2];
            FftSize = FftSizes.Contains(NodeSettings.GetInt(Current, "fftSize", 4096)) ? NodeSettings.GetInt(Current, "fftSize", 4096) : 4096;
            Smoothing = Math.Clamp(NodeSettings.GetDouble(Current, "smoothing", 0.6), 0, 0.95);
            ScopeMs = Math.Clamp(NodeSettings.GetDouble(Current, "scopeMs", 20), 5, 100);
        });
    }

    public IReadOnlyList<ApiItem<string>> ViewChoices { get; } = [new("spectrum", Strings.Settings_Analyzer_ViewSpectrum), new("scope", Strings.Settings_Analyzer_ViewScope)];

    public IReadOnlyList<ApiItem<AnalyzerChannel>> ChannelChoices { get; } =
        [new(AnalyzerChannel.Left, "L"), new(AnalyzerChannel.Right, "R"), new(AnalyzerChannel.Mix, "L+R")];

    public IReadOnlyList<int> FftSizes { get; } = [1024, 2048, 4096, 8192];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSpectrum))]
    public partial ApiItem<string>? SelectedView { get; set; }

    public bool IsSpectrum => SelectedView?.Api != "scope";

    [ObservableProperty]
    public partial ApiItem<AnalyzerChannel>? SelectedChannel { get; set; }

    [ObservableProperty]
    public partial int FftSize { get; set; }

    [ObservableProperty]
    public partial double Smoothing { get; set; }

    [ObservableProperty]
    public partial double ScopeMs { get; set; }

    partial void OnSelectedViewChanged(ApiItem<string>? value) => Commit(s => s["view"] = value?.Api ?? "spectrum");

    partial void OnSelectedChannelChanged(ApiItem<AnalyzerChannel>? value) => Commit(s => s["channel"] = (value?.Api ?? AnalyzerChannel.Mix).ToString());

    partial void OnFftSizeChanged(int value) => Commit(s => s["fftSize"] = value);

    partial void OnSmoothingChanged(double value) => Commit(s => s["smoothing"] = Math.Round(value, 2));

    partial void OnScopeMsChanged(double value) => Commit(s => s["scopeMs"] = Math.Round(value));

    /// <summary>今の音から、次に描く絵を作る (表示の部品が 30 回 / 秒ほど呼ぶ)。ノードがなければ null。</summary>
    public AnalyzerFrame? NextFrame()
    {
        if (_session.GetNode(Model.Id) is not AnalyzerNode node)
        {
            _lastNode = null;
            return _frame = null;
        }
        var channel = SelectedChannel?.Api ?? AnalyzerChannel.Mix;
        var written = node.Written;
        bool spectrum = IsSpectrum;
        bool fresh = !ReferenceEquals(node, _lastNode) || written != _lastWritten || channel != _lastChannel ||
            spectrum != _lastSpectrum || node.SampleRate != _lastSampleRate ||
            (spectrum ? FftSize != _lastFftSize : ScopeMs != _lastScopeMs);
        var frame = spectrum ? SpectrumFrame(node, channel, fresh) : ScopeFrame(node, channel, fresh);
        _lastNode = node;
        _lastWritten = written;
        _lastChannel = channel;
        _lastSpectrum = spectrum;
        _lastSampleRate = node.SampleRate;
        _lastFftSize = FftSize;
        _lastScopeMs = ScopeMs;
        return frame;
    }

    AnalyzerFrame Frame(bool spectrum, int sampleRate, System.Windows.Point[] line, System.Windows.Point[]? peak)
    {
        if (_frame == null || _frame.IsSpectrum != spectrum || _frame.SampleRate != sampleRate || !ReferenceEquals(_frame.Line, line))
            _frame = new AnalyzerFrame(spectrum, sampleRate, line, peak);
        return _frame;
    }

    AnalyzerFrame SpectrumFrame(AnalyzerNode node, AnalyzerChannel channel, bool fresh)
    {
        if (_calculator?.Size != FftSize)
        {
            _calculator = new SpectrumCalculator(FftSize);
            _spectrumSamples = new float[FftSize];
            _magnitudes = new float[FftSize / 2];
            fresh = true;
        }
        if (fresh)
        {
            node.CopyLatest(channel, _spectrumSamples);
            _calculator.Compute(_spectrumSamples, _magnitudes);
            SpectrumCalculator.ToColumns(_magnitudes, node.SampleRate, _columns);
        }
        else if (_spectrumSettled)
        {
            return Frame(true, node.SampleRate, _line, _peakLine);
        }
        var k = (float)Smoothing;
        bool settled = true;
        for (int c = 0; c < Columns; c++)
        {
            var db = Math.Max(_columns[c], (float)FloorDb);
            // 上がるときはすぐに、下がるときはならして、ゆっくり下げる
            _smoothed[c] = db >= _smoothed[c] ? db : _smoothed[c] * k + db * (1 - k);
            // 画面で識別できない差で更新が続かないよう、目標から 0.001 dB 以内なら収束させる。
            if (Math.Abs(_smoothed[c] - db) <= 0.001f) _smoothed[c] = db;
            _peaks[c] = Math.Max(_smoothed[c], _peaks[c] - 0.3f);
            if (Math.Abs(_peaks[c] - _smoothed[c]) <= 0.001f) _peaks[c] = _smoothed[c];
            settled &= _smoothed[c] == db && _peaks[c] == _smoothed[c];
            var x = (c + 0.5) / Columns;
            _line[c] = new(x, Math.Clamp(_smoothed[c] / FloorDb, 0, 1));
            _peakLine[c] = new(x, Math.Clamp(_peaks[c] / FloorDb, 0, 1));
        }
        _spectrumSettled = settled;
        return Frame(true, node.SampleRate, _line, _peakLine);
    }

    AnalyzerFrame ScopeFrame(AnalyzerNode node, AnalyzerChannel channel, bool fresh)
    {
        if (!fresh && _frame is { IsSpectrum: false }) return _frame;
        var length = Math.Clamp((int)(ScopeMs * node.SampleRate / 1000), 16, AnalyzerNode.RingLength / 2);
        if (_scopeSamples.Length != length * 2) _scopeSamples = new float[length * 2];
        node.CopyLatest(channel, _scopeSamples);
        var start = ScopeTrigger.Find(_scopeSamples, length);
        // 横の点は多すぎても見えないので、最大 1024 点に間引く
        var points = Math.Min(length, 1024);
        if (_scopeLine.Length != points) _scopeLine = new System.Windows.Point[points];
        for (int i = 0; i < points; i++)
        {
            var s = _scopeSamples[start + (int)((long)i * length / points)];
            _scopeLine[i] = new((double)i / (points - 1), Math.Clamp(0.5 - 0.5 * s, 0, 1));
        }
        return Frame(false, node.SampleRate, _scopeLine, null);
    }
}

public sealed partial class LevelMeterChannelViewModel(int channel) : ObservableObject
{
    double _held;
    public int Channel { get; } = channel;

    [ObservableProperty]
    public partial double MeterValue { get; set; } = -60;

    [ObservableProperty]
    public partial string LevelText { get; set; } = "-∞ dBFS";

    [ObservableProperty]
    public partial bool IsOverload { get; set; }

    public void Update(float peak)
    {
        _held = Math.Max(peak, _held * 0.85);
        var db = _held <= 1e-5 ? double.NegativeInfinity : 20 * Math.Log10(_held);
        MeterValue = Math.Clamp(db, -60, 0);
        LevelText = $"{(double.IsNegativeInfinity(db) ? "-∞" : db.ToString("F1"))} dBFS";
        IsOverload = _held > 1;
    }
}
