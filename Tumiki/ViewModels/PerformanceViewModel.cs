// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using Tumiki.Audio.Session;
using Tumiki.Core.Graph;
using Tumiki.Core.Project;
using Tumiki.Plugins;
using Tumiki.Plugins.Control;

namespace Tumiki.ViewModels;

/// <summary>
/// パフォーマンス画面の窓。選んだメーター・つまみ・エディタだけを、区画 (タイル) として大きく並べる。
/// 値の読み書きは、新しい道を作らず、既存の仕組み (外部操作と同じ <see cref="GraphSession.ControlNode"/>、エフェクトのつまみ、プラグインのパラメータ) を使う。
/// 窓が、33 ms ごとに <see cref="Tick"/> を呼ぶ (8 回に 1 回は、遅い更新も行う)。
/// </summary>
public sealed partial class PerformanceViewModel : ObservableObject, IDisposable
{
    const int SlowEvery = 8;

    readonly MainViewModel _main;
    readonly Dictionary<Guid, IReadOnlyList<ParameterValue>> _parameterCache = [];
    PerformanceSettings _settings;
    int _tick;

    public PerformanceViewModel(MainViewModel main)
    {
        _main = main;
        _settings = main.Session.Performance;
        _main.Editors.EmbeddedCloseRequested += OnEmbeddedCloseRequested;
        Rebuild();
    }

    public MainViewModel Main => _main;

    public GraphSession Session => _main.Session;

    public ObservableCollection<PerformanceTileViewModel> Tiles { get; } = [];

    public bool HasTiles => Tiles.Count > 0;

    /// <summary>画面の倍率 (DPI)。エディタの大きさを、画面の単位 (DIP) にするのに使う。窓が教える。</summary>
    public float Dpi { get; set; } = 1f;

    /// <summary>編集モード (区画の追加・削除・並べ替え・幅の変更ができる)。窓を開くたびに、編集モードで始まる (保存しない)。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsRunMode))]
    public partial bool IsEditing { get; set; } = true;

    public bool IsRunMode => !IsEditing;

    /// <summary>ロック。入れると、つまみやボタンの操作も止まる (MIDI / OSC は効く)。保存しない。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanOperate))]
    public partial bool IsLocked { get; set; }

    public bool CanOperate => !IsLocked;

    // ---- 更新 ----

    /// <summary>窓の更新 (33 ms ごと。見えている間だけ)。メーターは毎回、そのほかは 8 回に 1 回 (約 260 ms ごと) 読み直す。</summary>
    public void Tick()
    {
        var slow = _tick++ % SlowEvery == 0;
        if (slow)
        {
            // プロジェクトを開いたなどで、区画の並びが丸ごと入れ替わった
            if (!ReferenceEquals(_settings, Session.Performance))
            {
                _settings = Session.Performance;
                Rebuild();
            }
            _parameterCache.Clear();
        }
        foreach (var tile in Tiles.ToList()) tile.Poll(slow);
    }

    /// <summary>プラグインのパラメータの一覧を、1 回の更新で 1 度だけ読む (ブリッジでは、読むたびに通信になるため。同じプラグインの区画で共有する)。</summary>
    internal IReadOnlyList<ParameterValue> ParametersOf(Guid nodeId, IPluginNode node)
    {
        if (_parameterCache.TryGetValue(nodeId, out var cached)) return cached;
        IReadOnlyList<ParameterValue> values;
        try { values = node.IsLoaded ? node.GetParameterValues() : []; }
        catch { values = []; } // ブリッジが落ちたときなど。次の更新で、また試す
        _parameterCache[nodeId] = values;
        return values;
    }

    void OnEmbeddedCloseRequested(Guid? id)
    {
        foreach (var tile in Tiles.OfType<PerformanceEditorTileViewModel>().ToList())
            if (id == null || tile.Tile.NodeId == id) tile.ReleaseEditor();
    }

    // ---- 区画の作成と編集 ----

    void Rebuild()
    {
        foreach (var tile in Tiles) tile.Dispose();
        Tiles.Clear();
        foreach (var tile in _settings.Tiles) Tiles.Add(Create(tile));
        OnPropertyChanged(nameof(HasTiles));
    }

    PerformanceTileViewModel Create(PerformanceTile tile) => tile.Kind switch
    {
        PerformanceTileKinds.LevelMeter => new PerformanceLevelTileViewModel(this, tile),
        PerformanceTileKinds.Loudness => new PerformanceLoudnessTileViewModel(this, tile),
        PerformanceTileKinds.Gain => new PerformanceGainTileViewModel(this, tile),
        PerformanceTileKinds.Parameter => new PerformanceParameterTileViewModel(this, tile),
        PerformanceTileKinds.Mute => new PerformanceToggleTileViewModel(this, tile, NodeMode.Mute),
        PerformanceTileKinds.Bypass => new PerformanceToggleTileViewModel(this, tile, NodeMode.Bypass),
        PerformanceTileKinds.Editor => new PerformanceEditorTileViewModel(this, tile),
        _ => new PerformanceUnknownTileViewModel(this, tile), // 新しい版で作った区画。並びの番号がずれないよう、画面にも置く
    };

    /// <summary>区画の並びが変わった: プロジェクトに保存する印を付ける (取り消しの履歴には積まない。パッチの追加・削除と同じ)。</summary>
    void Changed()
    {
        Session.SetPerformance(_settings);
        Session.History.MarkModified();
        OnPropertyChanged(nameof(HasTiles));
    }

    public void AddTile(PerformanceTile tile)
    {
        PerformanceLayout.Add(_settings.Tiles, tile);
        Tiles.Add(Create(tile));
        Changed();
    }

    internal void RemoveTile(PerformanceTileViewModel tile)
    {
        if (!IsEditing || !PerformanceLayout.Remove(_settings.Tiles, tile.Id)) return;
        Tiles.Remove(tile);
        tile.Dispose();
        Changed();
    }

    internal void MoveTile(PerformanceTileViewModel tile, int delta)
    {
        var from = Tiles.IndexOf(tile);
        if (from >= 0) MoveTileTo(tile, from + delta);
    }

    /// <summary>区画を、指定の位置へ動かす (▲ ▼ と、ドラッグでの入れ替えが使う)。編集モードのときだけ。範囲の外・同じ位置は、何もしない。</summary>
    internal void MoveTileTo(PerformanceTileViewModel tile, int to)
    {
        if (!IsEditing) return;
        var from = Tiles.IndexOf(tile);
        if (from < 0 || !PerformanceLayout.Move(_settings.Tiles, from, to)) return;
        Tiles.Move(from, to);
        Changed();
    }

    /// <summary>ドラッグした区画を、落とした先の区画の位置へ入れ替える (落とした先の区画が、そのぶん、ずれる)。</summary>
    public void DropTile(PerformanceTileViewModel source, PerformanceTileViewModel target)
    {
        var to = Tiles.IndexOf(target);
        if (to >= 0) MoveTileTo(source, to);
    }

    internal void ChangeSpan(PerformanceTileViewModel tile, int delta)
    {
        if (!IsEditing || !PerformanceLayout.SetSpan(_settings.Tiles, tile.Id, tile.Tile.Span + delta)) return;
        tile.NotifySpanChanged();
        Changed();
    }

    internal void RenameTile(PerformanceTileViewModel tile, string title)
    {
        if (tile.Tile.Title == title) return;
        tile.Tile.Title = string.IsNullOrWhiteSpace(title) ? null : title.Trim();
        Changed();
    }

    public void Dispose()
    {
        _main.Editors.EmbeddedCloseRequested -= OnEmbeddedCloseRequested;
        foreach (var tile in Tiles) tile.Dispose();
        Tiles.Clear();
    }
}
