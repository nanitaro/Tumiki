// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;
using Tumiki.Audio.Nodes;
using Tumiki.Audio.Session;
using Tumiki.Core.Graph;
using Tumiki.Core.Plugins;
using Tumiki.Core.Localization;
using Tumiki.Core.Logging;
using Tumiki.Core.Project;
using Tumiki.Plugins;
using Tumiki.Plugins.Scanning;
using Tumiki.Resources;

namespace Tumiki.ViewModels;

public sealed partial class MainViewModel : ObservableObject, IDisposable
{
    readonly GraphSession _session = new();
    readonly PluginScanService _scanner = new();
    readonly DispatcherTimer _timer;
    int _addCount;

    // プラグインのお気に入り・タグ・最近使った順と、ユーザープリセットも、同じ <exe>\UserData に置く
    readonly PluginMetaStore _pluginMeta = new(Path.Combine(AppContext.BaseDirectory, "UserData", "pluginmeta.json"));
    readonly UserPresetStore _presets = new(Path.Combine(AppContext.BaseDirectory, "UserData", "presets"));

    // 付属のノードのお気に入り・最近使った順
    readonly NodeMetaStore _nodeMeta = new(Path.Combine(AppContext.BaseDirectory, "UserData", "nodemeta.json"));

    public MainViewModel()
    {
        _projectFiles = new ProjectWorkspace(_session, Path.Combine(AppContext.BaseDirectory, "UserData"));
        // 汎用エディタの窓の大きさは、本体の設定ではなく、プロジェクトにノードごとに覚える
        Editors.GetGenericEditorSize = id => _session.GetGenericEditorSize(id) is { } size ? new Size(size.Width, size.Height) : null;
        Editors.GenericEditorResized = (id, size) => _session.SetGenericEditorSize(id, size.Width, size.Height);
        SyncRecentFiles();
        NodeBrowser = new NodeBrowserViewModel(NodeTypes, _nodeMeta, type => AddNode(type));
        PluginBrowser = new PluginBrowserViewModel(_scanner, _pluginMeta, plugin => AddPlugin(plugin));
        PluginBrowser.ResultChanged += (_, _) => ReloadNewlyTrustedPlugins();
        QuickAdd = new QuickAddViewModel(
            () => QuickAddSearch.BuildItems(NodeTypes, PluginBrowser.AllPlugins, _pluginMeta, _nodeMeta),
            (items, source) => QuickConnect.Filter(items, source, _session.PreviewPorts, PluginNodes.DefaultPortsFor),
            (item, source) =>
            {
                if (item.Node != null) AddNode(item.Node, source);
                else if (item.Plugin != null) AddPlugin(item.Plugin, source);
            });
        // スキャン中は検索フォルダを変えさせない (スキャンのスレッドが一覧を読んでいるため)
        PluginBrowser.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(PluginBrowserViewModel.IsScanning)) OpenPluginSearchPathsCommand.NotifyCanExecuteChanged();
        };
        _session.Changed += (_, _) => RefreshStatus();
        Nodes.CollectionChanged += (_, _) => RefreshBypassAvailability();
        _session.History.Changed += (_, _) =>
        {
            OnHistoryChanged();
            UpdateTitle();
        };
        // 重いプラグインの読み込み中も画面が止まらないよう、別のスレッドで読み込む
        _session.AsyncLoading = true;
        _session.NodeLoaded += (_, e) => OnNodeLoaded(e);
        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        _timer.Tick += (_, _) =>
        {
            _session.Tick();
            SelectedNode?.Settings?.Refresh();
            WatchPluginEdits();
            RefreshStatus();
            AutoSaveIfNeeded();
        };
        _timer.Start();
        BlockedPluginSettingsViewModel.ReplaceHandler = ReplacePluginNode;
        // 外部操作 (OSC、MIDI の割り当て) は、つまみの動きに付いてこられるよう、短い間隔で受け取る
        _session.ControlChangedNode += (_, id) => OnControlChangedNode(id);
        _controlTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(20) };
        _controlTimer.Tick += (_, _) =>
        {
            _session.PumpControl();
            // 足で曲を送る (次のパッチ) のに、遅れが目立たないよう、パッチの頼みも短い間隔で受け取る
            PollPatchRequest();
        };
        _controlTimer.Start();
        RefreshStatus();

        // 起動時に、新しく入れたプラグインがないか調べる (前回と変わらないものは読み込まないので速い)
        _ = PluginBrowser.ScanAsync();
    }

    public IReadOnlyList<NodeTypeInfo> NodeTypes { get; } = [.. NodeRegistry.Types.Where(t => t.InPalette)];

    public NodeBrowserViewModel NodeBrowser { get; }

    public PluginBrowserViewModel PluginBrowser { get; }

    public QuickAddViewModel QuickAdd { get; }

    public PluginEditorManager Editors { get; } = new();

    /// <summary>セッション (パフォーマンス画面など、別の窓が、グラフとつまみを読み書きするために使う)。</summary>
    public GraphSession Session => _session;

    public ObservableCollection<NodeViewModel> Nodes { get; } = [];

    public ObservableCollection<ConnectionViewModel> Connections { get; } = [];

    public PendingConnectionViewModel PendingConnection { get; } = new();

    [ObservableProperty]
    public partial NodeViewModel? SelectedNode { get; set; }

    partial void OnSelectedNodeChanged(NodeViewModel? value)
    {
        if (value != null) QueueBringSelectedNodesToFront();
        value?.Settings?.Refresh();
        RefreshBypassAvailability();
    }

    [ObservableProperty]
    public partial string Title { get; set; } = "Tumiki";

    [ObservableProperty]
    public partial bool IsRunning { get; set; }

    [ObservableProperty]
    public partial string EngineStatus { get; set; } = "";

    /// <summary>状態欄の「処理負荷」の説明 (CPU 使用率と取り違えないように)。停止中は null で、ツールチップを出さない。</summary>
    [ObservableProperty]
    public partial string? EngineStatusToolTip { get; set; }

    [ObservableProperty]
    public partial string ErrorStatus { get; set; } = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusMessage))]
    [NotifyPropertyChangedFor(nameof(StatusToolTip))]
    public partial string WarningStatus { get; set; } = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusMessage))]
    [NotifyPropertyChangedFor(nameof(StatusToolTip))]
    public partial string AudioDiagnosticStatus { get; set; } = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusToolTip))]
    public partial string AudioDiagnosticDetails { get; set; } = "";

    /// <summary>直近の操作の結果 (接続できなかった理由など)。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusMessage))]
    [NotifyPropertyChangedFor(nameof(StatusToolTip))]
    public partial string Message { get; set; } = "";

    public string StatusMessage => string.Join(" / ", new[] { WarningStatus, AudioDiagnosticStatus, Message }.Where(s => !string.IsNullOrEmpty(s)));

    public string StatusToolTip => string.Join(Environment.NewLine,
        new[] { WarningStatus, Message, AudioDiagnosticDetails }.Where(s => !string.IsNullOrEmpty(s)));

    // ---- パッチ ----

    public ObservableCollection<string> PatchNames { get; } = [];

    bool _syncingPatches;

    // 切り替えの手順。画面スレッドの SynchronizationContext で続くので、await のあとも画面スレッド
    PatchSwitchCoordinator? _patchSwitcherField;

    PatchSwitchCoordinator _patchSwitcher => _patchSwitcherField ??= new PatchSwitchCoordinator(
        () => _session.IsRunning,
        () => _session.PatchSwitch.FadeMs,
        (target, ms) => _session.Engine.OutputGain.FadeTo(target, ms),
        SwitchToPatchNow,
        ms => Task.Delay(ms));

    /// <summary>パッチの一覧の選択。変えると、そのパッチのグラフに切り替わる。</summary>
    [ObservableProperty]
    public partial int SelectedPatchIndex { get; set; } = -1;

    [ObservableProperty]
    public partial string PatchName { get; set; } = "";

    public bool HasPatches => PatchNames.Count > 0;

    partial void OnSelectedPatchIndexChanged(int value)
    {
        if (_syncingPatches || value < 0 || value == _session.CurrentPatch) return;
        SwitchToPatch(value);
    }

    partial void OnPatchNameChanged(string value)
    {
        if (_syncingPatches || SelectedPatchIndex < 0 || value.Length == 0) return;
        _session.RenamePatch(SelectedPatchIndex, value);
        _session.History.MarkModified();
        _syncingPatches = true;
        try { PatchNames[SelectedPatchIndex] = value; }
        finally { _syncingPatches = false; }
    }

    void SyncPatches()
    {
        _syncingPatches = true;
        try
        {
            PatchNames.Clear();
            foreach (var p in _session.Patches) PatchNames.Add(p.Name);
            SelectedPatchIndex = _session.CurrentPatch;
            PatchName = _session.CurrentPatch >= 0 ? _session.Patches[_session.CurrentPatch].Name : "";
        }
        finally
        {
            _syncingPatches = false;
        }
        OnPropertyChanged(nameof(HasPatches));
        PatchesSynced?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>パッチの一覧・順番・名前・メモ・今のパッチが変わった (セットリストの窓が、一覧を読み直す)。</summary>
    public event EventHandler? PatchesSynced;

    /// <summary>エンジンが動いているときは、出力を短くフェードして切り替える (プチ音を防ぐ)。</summary>
    void SwitchToPatch(int index) => _ = _patchSwitcher.SwitchAsync(index);

    void SwitchToPatchNow(int index)
    {
        // 使い回さないノードは破棄されるので、先にエディタを閉じる
        Editors.CloseAll();
        var warnings = _session.SwitchPatch(index);
        RebuildAll();
        SyncPatches();
        Message = warnings.Count > 0 ? string.Join(" / ", warnings) : "";
    }

    /// <summary>
    /// 「次のパッチ」(steps = 1) / 「前のパッチ」(steps = −1)。続けて呼ばれたときは、切り替え中の移り先を基準に、1 つずつ進める
    /// (今のパッチは、フェードの待ちが終わるまで変わらないため)。端の動きは、設定の「端で止まる / 回る」。
    /// </summary>
    public void StepPatch(int steps)
    {
        var from = _patchSwitcher.TargetIndex ?? _session.CurrentPatch;
        var target = PatchStepper.Resolve(from, steps, _session.Patches.Count, _session.PatchSwitch.WrapAround);
        if (target < 0 || target == from) return; // パッチがない、または端で止まった
        SwitchToPatch(target);
    }

    /// <summary>セットリストの窓などから、番号を指定して切り替える。</summary>
    public void GoToPatch(int index)
    {
        if (index < 0 || index >= _session.Patches.Count) return;
        if (index == (_patchSwitcher.TargetIndex ?? _session.CurrentPatch)) return;
        SwitchToPatch(index);
    }

    public int CurrentPatchIndex => _session.CurrentPatch;

    /// <summary>「MIDI でパッチを切り替える」が入っているか (セットリストの窓が、「PC n」を出すかを決める)。</summary>
    public bool PatchMidiSwitchEnabled => _session.PatchSwitch.Enabled;

    public IReadOnlyList<PatchDocument> PatchList => _session.Patches;

    public bool PatchWrapAround
    {
        get => _session.PatchSwitch.WrapAround;
        set
        {
            if (_session.PatchSwitch.WrapAround == value) return;
            _session.SetPatchWrap(value);
            _session.History.MarkModified();
            OnPropertyChanged();
        }
    }

    /// <summary>パッチの順番を入れ替える (from 番目を to 番目へ)。取り消しの履歴には積まない (パッチの追加・削除・名前の変更と同じ)。</summary>
    public void MovePatch(int from, int to)
    {
        _session.MovePatch(from, to);
        _session.History.MarkModified();
        SyncPatches();
    }

    public void SetPatchNote(int index, string note)
    {
        if (index < 0 || index >= _session.Patches.Count || _session.Patches[index].Note == note) return;
        _session.SetPatchNote(index, note);
        _session.History.MarkModified();
    }

    [RelayCommand]
    void AddPatch()
    {
        _session.AddPatch();
        _session.History.MarkModified();
        SyncPatches();
        Message = Strings.Status_PatchCopied;
    }

    [RelayCommand]
    void RemovePatch()
    {
        if (SelectedPatchIndex < 0) return;
        Editors.CloseAll();
        _session.RemovePatch(SelectedPatchIndex);
        _session.History.MarkModified();
        RebuildAll();
        SyncPatches();
    }

    Views.PerformanceWindow? _performanceWindow;

    /// <summary>パフォーマンス画面を開く (1 つだけ。開いていれば前面に出す)。選んだメーター・つまみ・エディタだけを大きく並べる、独立した窓。</summary>
    [RelayCommand]
    void OpenPerformance()
    {
        if (_performanceWindow is { } open)
        {
            if (open.WindowState == WindowState.Minimized) open.WindowState = WindowState.Normal;
            open.Activate();
            return;
        }
        var window = new Views.PerformanceWindow(this);
        window.Closed += (_, _) => _performanceWindow = null;
        _performanceWindow = window;
        window.Show();
    }

    Views.SetlistWindow? _setlistWindow;

    /// <summary>セットリストの窓を開く (1 つだけ。開いていれば前面に出す)。メイン画面とは独立した窓で、別のモニターに置ける。</summary>
    [RelayCommand]
    void OpenSetlist()
    {
        if (_setlistWindow is { } open)
        {
            if (open.WindowState == WindowState.Minimized) open.WindowState = WindowState.Normal;
            open.Activate();
            return;
        }
        var window = new Views.SetlistWindow(this);
        window.Closed += (_, _) => _setlistWindow = null;
        _setlistWindow = window;
        window.Show();
    }

    [RelayCommand]
    void OpenPatchSwitch()
    {
        var vm = new PatchSwitchViewModel(_session.PatchSwitch);
        var window = new Views.PatchSwitchWindow { DataContext = vm, Owner = Application.Current.MainWindow };
        if (window.ShowDialog() != true) return;
        _session.SetPatchSwitch(vm.ToSettings());
        _session.History.MarkModified();
    }

    /// <summary>MIDI のプログラムチェンジで頼まれたパッチへ切り替える (タイマーから)。</summary>
    void PollPatchRequest()
    {
        // 番号の指定を先に、そのあとに「次へ / 前へ」の歩数 (同じ更新で、両方届くことがある)
        var request = _session.TakePatchRequest();
        if (request >= 0)
        {
            if (request >= _session.Patches.Count) Message = string.Format(Strings.Status_PatchMissing, request + 1, _session.Patches.Count);
            else if (request != _session.CurrentPatch) SwitchToPatch(request);
        }
        var steps = _session.TakePatchSteps();
        if (steps != 0) StepPatch(steps);
    }

    // ---- ノードと接続 ----

    /// <summary>付属のノードを足す (ノード一覧からも、Ctrl+K の検索からも、この経路)。</summary>
    void AddNode(NodeTypeInfo type, ConnectorViewModel? from = null)
    {
        var (x, y) = PositionFor(from);
        var model = _session.AddNode(type.TypeId, x, y);
        PushAdded(model, Strings.History_AddNode, from);
        AddAndSelect(model);
        SyncConnections(); // つないだ接続の線は、ノードの表示ができてから作る
        // 最近使った順の先頭に置く
        _nodeMeta.MarkUsed(type.TypeId);
        NodeBrowser.RefreshAfterUse();
    }

    /// <summary>スキャンで見つけたプラグインのノードを追加する。</summary>
    void AddPlugin(PluginInfo plugin, ConnectorViewModel? from = null)
    {
        var (x, y) = PositionFor(from);
        var model = _session.AddNode(PluginNodes.TypeIdFor(plugin), x, y, PluginNodes.CreateSettings(plugin), plugin.Name);
        PushAdded(model, Strings.History_AddPlugin, from);
        AddAndSelect(model);
        SyncConnections();
        // 最近使った順の先頭に置く (一覧からでも、「検索して追加」からでも)
        _pluginMeta.MarkUsed(plugin);
        PluginBrowser.RefreshAfterUse();
        if (_session.GetNode(model.Id) is IPluginNode { Error: { } error }) Message = $"{plugin.Name}: {error}";
    }

    /// <summary>
    /// 足したノードを履歴に積む。ポートからドラッグして足したとき (from あり) は、つなぐところまでを 1 回の操作にする
    /// (元に戻すのが 1 回で済むように)。
    /// </summary>
    void PushAdded(NodeModel model, string label, ConnectorViewModel? from)
    {
        var commands = new List<IEditCommand> { new AddNodeCommand(model.Id, label) };
        if (from != null && QuickConnect.FindTarget(model.Ports, from.Port) is { } target)
        {
            var connection = QuickConnect.Connection(from.Node.Id, from.Port, model.Id, target);
            if (_session.Connect(connection) == ConnectionCheck.Ok) commands.Add(new ConnectionsCommand(Strings.History_Connect, [], [connection]));
        }
        _session.History.Push(commands.Count == 1 ? commands[0] : new CompositeCommand(label, commands));
    }

    /// <summary>ドラッグで足すときは、離した場所 (出力から来たなら、その右に出るよう、入力からなら左に出るよう、ずらす)。</summary>
    (double X, double Y) PositionFor(ConnectorViewModel? from)
    {
        if (from == null || QuickAdd.DropPosition is not { } p) return NextPosition();
        return (from.IsInput ? p.X - NodeWidth : p.X, p.Y - 20);
    }

    /// <summary>ポートを離した場所。画面側がマウス位置から求めて渡す。</summary>
    public Func<Point>? DropPositionProvider { get; set; }

    void OpenQuickConnect(ConnectorViewModel source) => QuickAdd.OpenForConnection(source, DropPositionProvider?.Invoke());

    // ノードの大きさの見積もり (キャンバスの上で、重ならない場所を探すため)。高さは、ポートの数で決まる
    const double NodeWidth = 220;

    static double NodeHeight(NodeViewModel node) => 52 + 23 * Math.Max(node.Inputs.Count, node.Outputs.Count);

    /// <summary>
    /// 新しいノードの位置。左上から、3 列の格子の上を探して、いまあるノード (サブグラフやミキサーのように背が高いものも) と重ならない、
    /// 最初の空きに置く。
    /// </summary>
    (double X, double Y) NextPosition()
    {
        _addCount++;
        const double height = 120; // 追加するノードの高さの見積もり (標準的なもの)
        for (double y = 60; y < 4000; y += 40)
        {
            for (int column = 0; column < 3; column++)
            {
                var x = 60 + column * (NodeWidth + 20);
                var free = !Nodes.Any(n =>
                    x < n.Location.X + NodeWidth && x + NodeWidth > n.Location.X &&
                    y < n.Location.Y + NodeHeight(n) && y + height > n.Location.Y);
                if (free) return (x, y);
            }
        }
        return (60, 60);
    }

    void AddAndSelect(NodeModel model)
    {
        var vm = CreateNodeViewModel(model);
        Nodes.Add(vm);
        SelectedNode = vm;
    }

    NodeViewModel CreateNodeViewModel(NodeModel model)
    {
        var vm = new NodeViewModel(model, NodeSettingsViewModel.Create(_session, model, OnNodeSettingsUpdated, Editors, _presets), n => _session.SetNodePosition(n.Id, n.Location.X, n.Location.Y))
        {
            Resized = OnCommentResized,
            ZOrder = Nodes.Select(n => n.ZOrder).DefaultIfEmpty(-1).Max() + 1,
        };
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(NodeViewModel.IsSelected) && vm.IsSelected) QueueBringSelectedNodesToFront();
            if (e.PropertyName is nameof(NodeViewModel.IsSelected) or nameof(NodeViewModel.CanBypass)) RefreshBypassAvailability();
        };
        return vm;
    }

    bool _bringSelectedNodesToFrontQueued;

    void QueueBringSelectedNodesToFront()
    {
        if (_bringSelectedNodesToFrontQueued) return;
        _bringSelectedNodesToFrontQueued = true;
        // 範囲選択などによる一連の選択変更が終わってから、一群をまとめて前面へ出す。
        Dispatcher.CurrentDispatcher.BeginInvoke(() =>
        {
            _bringSelectedNodesToFrontQueued = false;
            var selected = SelectedNodes().ToHashSet();
            // 同じグループ内の前後関係は維持する。連番を振り直し、値が増え続けるのも防ぐ。
            var ordered = Nodes.Where(n => !n.IsComment)
                .OrderBy(n => selected.Contains(n))
                .ThenBy(n => n.ZOrder).ToList();
            for (int i = 0; i < ordered.Count; i++) ordered[i].ZOrder = i;
        }, DispatcherPriority.Background);
    }

    /// <summary>選ばれているノード (複数選べる)。1 つだけ選んでいるときは、設定欄に出ているノードも含める。</summary>
    List<NodeViewModel> SelectedNodes()
    {
        var selected = Nodes.Where(n => n.IsSelected).ToList();
        if (SelectedNode != null && !selected.Contains(SelectedNode) && selected.Count == 0) selected.Add(SelectedNode);
        return selected;
    }

    [RelayCommand]
    void DeleteSelected()
    {
        var selected = SelectedNodes();
        if (selected.Count == 0) return;
        foreach (var node in selected) Editors.Close(node.Id);
        // 消す前にノードの状態と接続を書き出すので、元に戻せる
        _session.History.Execute(new RemoveNodesCommand([.. selected.Select(n => n.Id)]), _session);
        foreach (var node in selected) Nodes.Remove(node);
        SelectedNode = null;
        SyncConnections();
    }

    // ---- コピー / 貼り付け / 複製 ----

    /// <summary>同じものを続けて貼り付けた回数 (貼り付けるたびに少しずつずらして、重ならないようにする)。</summary>
    int _pasteCount;

    /// <summary>貼り付けや複製で、元の位置からずらす量。</summary>
    const double PasteOffset = 40;

    [RelayCommand]
    void CopySelected()
    {
        var selected = SelectedNodes();
        if (selected.Count == 0) return;
        var clip = NodeClip.Capture(_session, [.. selected.Select(n => n.Id)]);
        try
        {
            Clipboard.SetData(NodeClip.ClipboardFormat, clip.ToJson());
            _pasteCount = 0;
            Message = string.Format(Strings.Status_Copied, selected.Count);
        }
        catch (System.Runtime.InteropServices.ExternalException ex)
        {
            // ほかのアプリがクリップボードを使っている
            Message = string.Format(Strings.Status_CopyFailed, ex.Message);
        }
    }

    [RelayCommand]
    void Paste()
    {
        NodeClip? clip = null;
        try
        {
            // 文字列だけを受け取る (ほかのアプリが同じ名前の形式で、別の型のデータを置いても、復元しない)
            if (Clipboard.TryGetData<string>(NodeClip.ClipboardFormat, out var json) && json != null) clip = NodeClip.FromJson(json);
        }
        catch (System.Runtime.InteropServices.ExternalException ex)
        {
            Message = string.Format(Strings.Status_PasteFailed, ex.Message);
            return;
        }
        if (clip == null || clip.Nodes.Count == 0)
        {
            Message = Strings.Status_NothingToPaste;
            return;
        }
        _pasteCount++;
        PasteClip(clip, PasteOffset * _pasteCount, duplicate: false);
    }

    [RelayCommand]
    void DuplicateSelected()
    {
        var selected = SelectedNodes();
        if (selected.Count == 0) return;
        PasteClip(NodeClip.Capture(_session, [.. selected.Select(n => n.Id)]), PasteOffset, duplicate: true);
    }

    /// <summary>新しい ID を振って置き、置いたノードを選ぶ。1 つの操作として履歴に積む。</summary>
    void PasteClip(NodeClip clip, double offset, bool duplicate)
    {
        var (nodes, connections) = clip.WithNewIds(offset, offset);
        // 知らない種類のノード (入っていないプラグインの種類など) は置けないので、先に外す
        var known = nodes.Where(n => NodeRegistry.Find(n.TypeId) != null).ToList();
        // マスター出力は 1 つだけ (貼り付けで増やさない)
        _session.LimitMasterOutputs(known, includeExisting: true);
        // テンポをファイルに合わせる再生ノードも 1 つだけ
        _session.LimitTempoSources(known, includeExisting: true);
        var knownIds = known.Select(n => n.Id).ToHashSet();
        var command = new PasteNodesCommand(known, [.. connections.Where(c => knownIds.Contains(c.SourceNodeId) && knownIds.Contains(c.TargetNodeId))], duplicate ? Strings.History_Duplicate : Strings.History_Paste);
        try
        {
            _session.History.Execute(command, _session);
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
        {
            Message = string.Format(duplicate ? Strings.Status_DuplicateFailed : Strings.Status_PasteFailed, ex.Message);
            RebuildAll();
            return;
        }
        RebuildAll();
        foreach (var node in Nodes.Where(n => knownIds.Contains(n.Id))) node.IsSelected = true;
        Message = known.Count == nodes.Count
            ? string.Format(duplicate ? Strings.Status_Duplicated : Strings.Status_Pasted, known.Count)
            : string.Format(duplicate ? Strings.Status_DuplicatedPartial : Strings.Status_PastedPartial, known.Count, nodes.Count - known.Count);
    }

    [RelayCommand]
    void GroupSelected()
    {
        var selected = SelectedNodes();
        if (selected.Count == 0)
        {
            Message = Strings.Status_SelectToGroup;
            return;
        }
        try
        {
            foreach (var node in selected) Editors.Close(node.Id);
            var command = new GroupCommand([.. selected.Select(n => n.Id)]);
            _session.History.Execute(command, _session);
            RebuildAll();
            SelectedNode = Nodes.FirstOrDefault(n => n.Id == command.GroupId);
            Message = string.Format(Strings.Status_Grouped, selected.Count);
        }
        catch (InvalidOperationException ex)
        {
            Message = ex.Message;
        }
    }

    [RelayCommand]
    void UngroupSelected()
    {
        var selected = SelectedNodes().Where(n => n.Model.TypeId == SubgraphNode.TypeId).ToList();
        if (selected.Count == 0)
        {
            Message = Strings.Status_SelectToUngroup;
            return;
        }
        var commands = selected.Select(n => new UngroupCommand(n.Id)).ToList();
        _session.History.Execute(new CompositeCommand(Strings.History_Ungroup, commands), _session);
        var restored = commands.SelectMany(c => c.Restored).ToList();
        RebuildAll();
        foreach (var node in Nodes.Where(n => restored.Contains(n.Id))) node.IsSelected = true;
        Message = string.Format(Strings.Status_Ungrouped, restored.Count);
    }

    [RelayCommand]
    void Connect(object? parameter)
    {
        // Nodify の ConnectionCompletedCommand は (接続元, 接続先) の ValueTuple を渡す
        if (parameter is not ValueTuple<object, object?> { Item1: ConnectorViewModel a } tuple) return;
        if (tuple.Item2 is not ConnectorViewModel b)
        {
            // ノードの上で離したときは何もしない。何もない所で離したら、つなげるノードを検索して足す
            if (tuple.Item2 is not NodeViewModel) OpenQuickConnect(a);
            return;
        }
        var (source, target) = a.IsInput ? (b, a) : (a, b);
        var connection = new ConnectionModel(source.Node.Id, source.Port.Id, target.Node.Id, target.Port.Id);
        var check = _session.Connect(connection);
        if (check == ConnectionCheck.Ok) _session.History.Push(new ConnectionsCommand(Strings.History_Connect, [], [connection]));
        Message = check switch
        {
            ConnectionCheck.Ok => "",
            ConnectionCheck.KindMismatch => Strings.Connect_KindMismatch,
            ConnectionCheck.DirectionMismatch => Strings.Connect_DirectionMismatch,
            ConnectionCheck.WouldCreateCycle => Strings.Connect_Cycle,
            ConnectionCheck.AlreadyConnected => Strings.Connect_AlreadyConnected,
            _ => string.Format(Strings.Connect_Failed, check),
        };
        SyncConnections();
    }

    [RelayCommand]
    void DisconnectConnector(ConnectorViewModel? connector)
    {
        if (connector == null) return;
        var removed = Connections.Where(c => c.Source == connector || c.Target == connector).Select(c => c.Model).ToList();
        if (removed.Count > 0) _session.History.Execute(new ConnectionsCommand(Strings.History_Disconnect, removed, []), _session);
        SyncConnections();
    }

    [RelayCommand]
    void RemoveConnection(ConnectionViewModel? connection)
    {
        if (connection == null) return;
        _session.History.Execute(new ConnectionsCommand(Strings.History_Disconnect, [connection.Model], []), _session);
        SyncConnections();
    }

    // ---- 接続の付け替え (グリップドラッグ) ----

    ConnectionViewModel? _reconnectConn;
    ConnectorViewModel? _reconnectFixedSource;

    /// <summary>グリップのドラッグ開始。接続線の TARGET 端を動かせるようにする。</summary>
    public void BeginReconnectTarget(ConnectionViewModel conn)
    {
        _reconnectConn = conn;
        _reconnectFixedSource = conn.Source;
        conn.DragTargetAnchor = conn.Target.Anchor;
        conn.IsDraggingTarget = true;
    }

    /// <summary>ドラッグ中のカーソル位置を更新する（図形座標で渡す）。</summary>
    public void UpdateReconnectDragPoint(Point diagramPoint)
    {
        if (_reconnectConn == null) return;
        _reconnectConn.DragTargetAnchor = diagramPoint;
    }

    /// <summary>グリップのドラッグ完了。有効なコネクタなら付け替え、空きなら削除、無効なら元に戻す。</summary>
    public void CompleteReconnectTarget(ConnectorViewModel? targetConnector)
    {
        if (_reconnectConn == null) return;
        var conn = _reconnectConn;
        var fixedSource = _reconnectFixedSource!;
        _reconnectConn = null;
        _reconnectFixedSource = null;
        conn.IsDraggingTarget = false;

        if (targetConnector == null)
        {
            // ポートではない場所でリリース → 接続を削除
            _session.History.Execute(new ConnectionsCommand(Strings.History_Disconnect, [conn.Model], []), _session);
        }
        else if (targetConnector != conn.Target)
        {
            // 別のポートでリリース → 付け替えを試みる（SOURCE は fixedSource で固定）
            var (src, tgt) = fixedSource.IsInput ? (targetConnector, fixedSource) : (fixedSource, targetConnector);
            var newModel = new ConnectionModel(src.Node.Id, src.Port.Id, tgt.Node.Id, tgt.Port.Id);
            var check = _session.Graph.CanConnect(newModel);
            if (check == ConnectionCheck.Ok)
            {
                _session.History.Execute(new ConnectionsCommand(Strings.History_Reconnect, [conn.Model], [newModel]), _session);
                Message = "";
            }
            else
            {
                Message = check switch
                {
                    ConnectionCheck.KindMismatch => Strings.Connect_KindMismatch,
                    ConnectionCheck.DirectionMismatch => Strings.Connect_DirectionMismatch,
                    ConnectionCheck.WouldCreateCycle => Strings.Connect_Cycle,
                    ConnectionCheck.AlreadyConnected => Strings.Connect_AlreadyConnected,
                    _ => string.Format(Strings.Connect_Failed, check),
                };
            }
        }
        // targetConnector == conn.Target の場合は同じ先なので変化なし

        SyncConnections();
    }

    // ---- バイパス / ミュート ----

    [RelayCommand(CanExecute = nameof(CanToggleBypass))]
    void ToggleBypass(NodeViewModel? node) => ToggleMode(node, NodeMode.Bypass);

    public bool HasBypassTargets => ModeTargets(null).Any(n => n.CanBypass);

    bool CanToggleBypass(NodeViewModel? node) =>
        (node == null || node.CanBypass) && ModeTargets(node).Any(n => n.CanBypass);

    void RefreshBypassAvailability()
    {
        OnPropertyChanged(nameof(HasBypassTargets));
        ToggleBypassCommand.NotifyCanExecuteChanged();
    }

    List<NodeViewModel> ModeTargets(NodeViewModel? clicked)
    {
        var targets = SelectedNodes();
        return clicked != null && !targets.Contains(clicked) ? [clicked] : targets;
    }

    [RelayCommand]
    void ToggleMute(NodeViewModel? node) => ToggleMode(node, NodeMode.Mute);

    /// <summary>
    /// 対象のノードをそのモードにする。対象が全部すでにそのモードなら、通常に戻す。
    /// 右クリックしたノードが選択に含まれていなければ、そのノードだけを対象にする。
    /// </summary>
    void ToggleMode(NodeViewModel? clicked, NodeMode mode)
    {
        var targets = ModeTargets(clicked);
        if (mode == NodeMode.Bypass) targets = targets.Where(n => n.CanBypass).ToList();
        if (targets.Count == 0) return;
        var to = targets.All(n => n.Model.Mode == mode) ? NodeMode.Normal : mode;
        var changes = targets.Where(n => n.Model.Mode != to).Select(n => (n.Id, n.Model.Mode, to)).ToList();
        if (changes.Count == 0) return;
        _session.History.Execute(new NodeModeCommand(mode == NodeMode.Bypass ? (to == NodeMode.Normal ? Strings.History_Unbypass : Strings.History_Bypass) : (to == NodeMode.Normal ? Strings.History_Unmute : Strings.History_Mute), changes), _session);
        foreach (var n in targets) n.SyncMode();
    }

    // ---- 外部操作 (MIDI の割り当てと OSC) ----

    readonly DispatcherTimer _controlTimer;

    /// <summary>外部操作で、ノードのモードや設定が変わった: キャンバスの表示と、設定欄を直す。</summary>
    void OnControlChangedNode(Guid id)
    {
        var node = Nodes.FirstOrDefault(n => n.Id == id);
        if (node == null) return;
        node.SyncMode();
        RefreshBypassAvailability();
        // 設定欄に出ているノードの設定 (ゲインなど) が変わったので、作り直して見せる
        if (SelectedNode == node) node.Settings = NodeSettingsViewModel.Create(_session, node.Model, OnNodeSettingsUpdated, Editors, _presets);
    }

    [RelayCommand]
    void OpenExternalControl()
    {
        var original = _session.Control;
        var vm = new ExternalControlViewModel(_session);
        var window = new Views.ExternalControlWindow { DataContext = vm, Owner = Application.Current.MainWindow };
        if (window.ShowDialog() == true)
        {
            _session.SetControl(vm.ToSettings());
            _session.History.MarkModified();
        }
        else if (vm.AppliedForLearn)
        {
            _session.SetControl(original); // ラーンのために反映した設定を、元に戻す
        }
    }

    // ---- 落ちたプラグインの記録 (読み込み中にアプリごと落ちたものは、次回から読み込まない) ----

    // 起動時に回収した、前回の読み込み中に落ちたプラグイン (ここで記録に入るので、このあと開くプロジェクトでも読み込まれない)
    readonly IReadOnlyList<BlockedPlugin> _crashedPlugins = PluginNodes.Guard.RecoverCrashed(PluginNodes.Blocks);

    /// <summary>前回、読み込み中に落ちたプラグインがあれば、そのことを 1 回だけ知らせる。</summary>
    void ReportCrashedPlugins()
    {
        if (_crashedPlugins.Count == 0) return;
        var names = string.Join("\n", _crashedPlugins.Select(p => $"・{p.Name}"));
        MessageBox.Show(Application.Current.MainWindow,
            string.Format(Strings.Status_CrashedPlugins, names),
            Strings.Status_CrashedPluginsTitle, MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    [RelayCommand]
    void OpenBlockedPlugins()
    {
        var window = new Views.BlockedPluginsWindow(PluginNodes.Blocks) { Owner = Application.Current.MainWindow };
        window.ShowDialog();
        if (window.Unblocked.Count == 0) return;
        // 解除したプラグインのノードを、いま読み込み直す
        foreach (var model in _session.Graph.Nodes.ToList())
            if (_session.GetNode(model.Id) is BlockedPluginNode node && window.Unblocked.Contains(node.Key))
                _session.UpdateNodeSettings(model.Id, model.Settings);
        RebuildAll();
    }

    /// <summary>
    /// スキャンし直して、読み込んでよいと分かったプラグイン (検索フォルダを足したものなど) のノードを、いま読み込み直す。
    /// 初めての起動で、キャッシュがまだないうちにプロジェクトを開いたときも、スキャンが終われば読み込まれる。
    /// </summary>
    void ReloadNewlyTrustedPlugins()
    {
        var reloaded = false;
        foreach (var model in _session.Graph.Nodes.ToList())
        {
            if (_session.GetNode(model.Id) is not BlockedPluginNode { Reason: PluginBlockReason.Unverified } node) continue;
            var format = node.Key[..Math.Max(0, node.Key.IndexOf('|'))];
            if (!PluginNodes.Trust.IsTrusted(format, model.Settings)) continue;
            _session.UpdateNodeSettings(model.Id, model.Settings);
            reloaded = true;
        }
        if (reloaded) RebuildAll();
    }

    // ---- プラグインの画面での変更を、「変更あり」にする ----

    readonly PluginChangeWatcher _pluginWatcher = new();
    int _watchTick;

    /// <summary>
    /// エディタが開いているプラグインのパラメータを、0.5 秒ごとに前回と比べ、変わっていれば「変更あり」にする
    /// (今までは、プラグインの画面で動かしても、タイトルの「*」も、閉じるときの確認も出なかった)。開いているノードだけ読む。
    /// </summary>
    void WatchPluginEdits()
    {
        if (++_watchTick % 2 != 0) return; // 250 ms の更新の、2 回に 1 回
        var open = Editors.OpenIds;
        _pluginWatcher.Prune(open);
        foreach (var id in open)
        {
            if (_session.GetNode(id) is not IPluginNode { IsLoaded: true } node) continue;
            IReadOnlyList<Tumiki.Plugins.Control.ParameterValue> values;
            try { values = node.GetParameterValues(); }
            catch { continue; } // ブリッジが落ちている間など。次の回に任せる
            if (_pluginWatcher.Check(id, values)) _session.History.MarkModified();
        }
    }

    // ---- プラグインの差し替え ----

    /// <summary>
    /// 選んだ (または右クリックした) プラグインのノードを、別のプラグインに差し替える。読み込めなかったもの・読み込まないものを、
    /// 別のプラグインにするのが主な使いかた。ID・位置・つなぎ先 (同じ名前のポート) は残す。取り消しで、元に戻せる。
    /// </summary>
    [RelayCommand]
    void ReplacePlugin(NodeViewModel? clicked)
    {
        var node = clicked ?? SelectedNodes() switch { [var only] => only, _ => null };
        if (node == null || !node.IsPlugin)
        {
            Message = Strings.Status_SelectPluginToReplace;
            return;
        }
        ReplacePluginNode(node.Id);
    }

    void ReplacePluginNode(Guid id)
    {
        var model = _session.Graph.FindNode(id);
        if (model == null) return;
        var plugin = Views.PluginPickerWindow.Ask(PluginBrowser.AllPlugins, _pluginMeta, model.Name);
        if (plugin == null) return;

        // 名前は、利用者が付けた名前なら残し、前のプラグインの名前のままなら、新しいプラグインの名前にする
        var previousPluginName = model.Settings["name"] is System.Text.Json.Nodes.JsonValue v && v.TryGetValue<string>(out var n) ? n : "";
        var replacement = new NodeDocument
        {
            Id = id,
            TypeId = PluginNodes.TypeIdFor(plugin),
            Name = previousPluginName.Length == 0 || model.Name == previousPluginName ? plugin.Name : model.Name,
            X = model.X,
            Y = model.Y,
            Settings = PluginNodes.CreateSettings(plugin),
            Mode = model.Mode,
        };
        var command = new ReplaceNodeCommand(id, replacement);
        Editors.Close(id);
        _session.History.Execute(command, _session);
        _pluginMeta.MarkUsed(plugin);
        PluginBrowser.RefreshAfterUse();
        RebuildAll();
        SelectedNode = Nodes.FirstOrDefault(x => x.Id == id);
        Message = command.DroppedConnections > 0
            ? string.Format(Strings.Status_ReplacedDropped, plugin.Name, command.DroppedConnections)
            : string.Format(Strings.Status_Replaced, plugin.Name);
    }

    // ---- キャンバスからプラグインのエディタを開く (右クリックとダブルクリック) ----

    /// <summary>右クリックした (なければ 1 つだけ選んでいる) ノードのプラグイン。プラグインでないノードや、読み込まないプラグインは null。</summary>
    IPluginNode? TargetPlugin(NodeViewModel? clicked, out Guid id)
    {
        var node = clicked ?? SelectedNodes() switch { [var only] => only, _ => null };
        id = node?.Id ?? Guid.Empty;
        return node != null && node.IsPlugin ? _session.GetNode(node.Id) as IPluginNode : null;
    }

    [RelayCommand]
    void OpenPluginEditor(NodeViewModel? clicked)
    {
        if (TargetPlugin(clicked, out var id) is { } plugin) Message = Editors.Open(id, plugin) ?? "";
    }

    [RelayCommand]
    void OpenPluginGenericEditor(NodeViewModel? clicked)
    {
        if (TargetPlugin(clicked, out var id) is { } plugin) Message = Editors.OpenGeneric(id, plugin) ?? "";
    }

    /// <summary>ノードのダブルクリック: エディタがあればエディタ、無いと分かっていれば汎用エディタ。プラグインでないノードでは何もしない。</summary>
    [RelayCommand]
    void OpenPluginDefaultEditor(NodeViewModel? clicked)
    {
        if (TargetPlugin(clicked, out var id) is not { } plugin) return;
        Message = (plugin.IsLoaded && !plugin.HasEditor ? Editors.OpenGeneric(id, plugin) : Editors.Open(id, plugin)) ?? "";
    }

    // ---- コメント / 枠 ----

    /// <summary>枠の大きさを変え終わった: 設定の幅と高さへ書いて、履歴に積む (取り消し 1 回で戻る)。</summary>
    void OnCommentResized(NodeViewModel node, Size size)
    {
        var width = Math.Round(Math.Max(CommentNode.MinWidth, size.Width));
        var height = Math.Round(Math.Max(CommentNode.MinHeight, size.Height));
        var (oldWidth, oldHeight) = CommentNode.SizeOf(node.Model.Settings);
        if (Math.Abs(width - oldWidth) < 0.5 && Math.Abs(height - oldHeight) < 0.5)
        {
            node.SyncComment();
            return;
        }
        var settings = (System.Text.Json.Nodes.JsonObject)node.Model.Settings.DeepClone();
        settings["width"] = width;
        settings["height"] = height;
        _session.History.Execute(new NodeSettingsCommand(node.Id, node.Model.Settings, settings), _session);
        node.SyncComment();
        // 設定欄に出ている幅と高さの欄も、新しい値にする
        if (SelectedNode == node) node.Settings = NodeSettingsViewModel.Create(_session, node.Model, OnNodeSettingsUpdated, Editors, _presets);
    }

    // ---- ノードの名前の変更 ----

    /// <summary>
    /// ノードの名前を変える (右クリックのメニューと F2)。右クリックしたノードがあればそれ、なければ選んでいるノード (1 つだけのとき)。
    /// 空の名前は受け付けない。確定したときだけ、履歴に積む。
    /// </summary>
    [RelayCommand]
    void RenameSelectedNode(NodeViewModel? clicked)
    {
        var node = clicked ?? SelectedNodes() switch { [var only] => only, _ => null };
        if (node == null) return;
        var name = Views.TextPromptWindow.Ask(Strings.Status_RenameTitle, Strings.Status_RenamePrompt, node.Title);
        if (name == null) return;
        name = name.Trim();
        if (name.Length == 0)
        {
            Message = Strings.Status_NameRequired;
            return;
        }
        if (name == node.Title) return;
        _session.History.Execute(new RenameNodeCommand(node.Id, node.Title, name), _session);
        node.SyncTitle();
    }

    // ---- ノードの移動 (ドラッグの前後の位置を、1 つの操作として履歴に積む) ----

    Dictionary<Guid, Point>? _dragStart;

    [RelayCommand]
    void ItemsDragStarted() => _dragStart = Nodes.ToDictionary(n => n.Id, n => n.Location);

    [RelayCommand]
    void ItemsDragCompleted()
    {
        if (_dragStart == null) return;
        var moves = Nodes
            .Where(n => _dragStart.TryGetValue(n.Id, out var from) && from != n.Location)
            .Select(n => (n.Id, _dragStart[n.Id].X, _dragStart[n.Id].Y, n.Location.X, n.Location.Y))
            .ToList();
        _dragStart = null;
        if (moves.Count > 0) _session.History.Push(new MoveNodesCommand(moves));
    }

    // ---- 元に戻す / やり直し ----

    public string UndoHeader => _session.History.NextUndo is { } c ? string.Format(Strings.Menu_Edit_UndoWithLabel, c.Label) : Strings.Menu_Edit_Undo;

    public string RedoHeader => _session.History.NextRedo is { } c ? string.Format(Strings.Menu_Edit_RedoWithLabel, c.Label) : Strings.Menu_Edit_Redo;

    void OnHistoryChanged()
    {
        UndoCommand.NotifyCanExecuteChanged();
        RedoCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(UndoHeader));
        OnPropertyChanged(nameof(RedoHeader));
    }

    bool CanUndo() => _session.History.CanUndo;

    bool CanRedo() => _session.History.CanRedo;

    [RelayCommand(CanExecute = nameof(CanUndo))]
    void Undo() => RunHistory(_session.History.NextUndo, () => _session.History.Undo(_session));

    [RelayCommand(CanExecute = nameof(CanRedo))]
    void Redo() => RunHistory(_session.History.NextRedo, () => _session.History.Redo(_session));

    void RunHistory(IEditCommand? command, Action action)
    {
        if (command == null) return;
        // 破棄されるノードの窓を残さない。対象は、その操作の内容を知っているコマンドから受け取る。
        if (command.EditorCloseTargets is { } targets)
        {
            foreach (var id in targets) Editors.Close(id);
        }
        else Editors.CloseAll();
        var selected = SelectedNode?.Id;
        try
        {
            action();
            Message = "";
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
        {
            // 読み込み中のノードはまとめられない、など。履歴はそのまま残るので、あとでやり直せる
            Message = string.Format(Strings.Status_UndoFailed, command.Label, ex.Message);
        }
        foreach (var id in Nodes.Select(n => n.Id).Where(id => _session.Graph.FindNode(id) == null).ToList()) Editors.Close(id);
        RebuildAll();
        SelectedNode = Nodes.FirstOrDefault(n => n.Id == selected);
    }

    // ---- テンポとトランスポート (グラフ全体で共有。プラグインのテンポ同期や、再生中かどうかに使われる) ----

    Tumiki.Audio.Engine.Transport Transport =>_session.Engine.Transport;

    public double Tempo
    {
        get => Transport.Tempo;
        set
        {
            if (Transport.Tempo == value) return;
            Transport.Tempo = value;
            _session.History.MarkModified();
            // 範囲外の値は丸められるので、丸めた値を欄に出し直す
            _shownTempo = Transport.Tempo;
            OnPropertyChanged();
        }
    }

    public int TimeSigNumerator
    {
        get => Transport.TimeSigNumerator;
        set
        {
            if (Transport.TimeSigNumerator == value) return;
            Transport.TimeSigNumerator = value;
            _session.History.MarkModified();
            _shownNumerator = Transport.TimeSigNumerator;
            OnPropertyChanged();
        }
    }

    public int TimeSigDenominator
    {
        get => Transport.TimeSigDenominator;
        set
        {
            if (Transport.TimeSigDenominator == value) return;
            Transport.TimeSigDenominator = value;
            _session.History.MarkModified();
            _shownDenominator = Transport.TimeSigDenominator;
            OnPropertyChanged();
        }
    }

    // 最後に画面へ知らせたテンポと拍子
    double _shownTempo = double.NaN;
    int _shownNumerator = -1;
    int _shownDenominator = -1;
    string? _shownPositionText, _shownPlayButtonText, _shownExternalSyncText;
    bool _shownExternalSync, _shownTransportEditable, _shownTempoEditable;

    /// <summary>
    /// テンポと拍子が、画面の外 (プロジェクトの読み込み、外部の MIDI クロックの追従) で変わっていたら、欄に知らせる。
    /// 変わっていないのに知らせると、入力中の欄の文字が元の値で上書きされて、テンポや拍子を変えられなくなる (250 ms ごとに戻っていた)。
    /// </summary>
    void NotifyTransportValues()
    {
        if (Transport.Tempo != _shownTempo)
        {
            _shownTempo = Transport.Tempo;
            OnPropertyChanged(nameof(Tempo));
        }
        if (Transport.TimeSigNumerator != _shownNumerator)
        {
            _shownNumerator = Transport.TimeSigNumerator;
            OnPropertyChanged(nameof(TimeSigNumerator));
        }
        if (Transport.TimeSigDenominator != _shownDenominator)
        {
            _shownDenominator = Transport.TimeSigDenominator;
            OnPropertyChanged(nameof(TimeSigDenominator));
        }
    }

    public string PlayButtonText => Transport.IsPlaying ? Strings.Main_Stop : Strings.Main_Play;

    /// <summary>再生位置を「小節 : 拍」で表したもの (1 から数える)。</summary>
    public string PositionText
    {
        get
        {
            var barLength = 4.0 * Transport.TimeSigNumerator / Transport.TimeSigDenominator;
            var ppq = Transport.PositionPpq;
            var bar = (long)Math.Floor(ppq / barLength);
            var beat = (int)Math.Floor((ppq - bar * barLength) / (4.0 / Transport.TimeSigDenominator));
            return $"{bar + 1} : {beat + 1}";
        }
    }

    /// <summary>外部の MIDI クロックに追従する設定か (テンポと再生の操作を止める)。</summary>
    public bool IsExternalSync => _session.IsClockFollowEnabled;

    public bool IsTransportEditable => !_session.IsClockFollowEnabled;

    /// <summary>テンポの欄を変えられるか (外部のクロックに追従する設定のとき、MIDI ファイルのテンポに合わせているときは、毎ブロック上書きされるので変えられない)。</summary>
    public bool IsTempoEditable => IsTransportEditable && !_session.IsTempoFromFile;

    /// <summary>テンポの横に出す、追従の状態。</summary>
    public string ExternalSyncText
    {
        get
        {
            var fromFile = _session.IsTempoFromFile ? Strings.Main_TempoFromFile : "";
            if (!_session.IsClockFollowEnabled) return fromFile;
            var external = _session.IsFollowingClock ? Strings.Main_ExternalSync : Strings.Main_ExternalSyncWaiting;
            return fromFile.Length == 0 ? external : $"{external} / {fromFile}";
        }
    }

    [RelayCommand]
    void OpenMidiSync()
    {
        var vm = new MidiSyncViewModel(_session.Sync);
        var window = new Views.MidiSyncWindow { DataContext = vm, Owner = Application.Current.MainWindow };
        if (window.ShowDialog() != true) return;
        _session.SetSync(vm.ToSettings());
        _session.History.MarkModified();
        RefreshTransport();
    }

    [RelayCommand]
    void TogglePlay()
    {
        Transport.IsPlaying = !Transport.IsPlaying;
        RefreshTransport();
    }

    [RelayCommand]
    void RewindTransport()
    {
        Transport.Rewind();
        RefreshTransport();
    }

    void NotifyTransportChange<T>(ref T shown, T value, string propertyName)
    {
        if (EqualityComparer<T>.Default.Equals(shown, value)) return;
        shown = value;
        OnPropertyChanged(propertyName);
    }

    void RefreshTransport()
    {
        // 外部のクロックに追従している間は、テンポもオーディオスレッドで変わる
        NotifyTransportValues();
        // 内部の再生位置が進んでも、小節・拍などの表示値が同じなら通知しない。
        NotifyTransportChange(ref _shownPositionText, PositionText, nameof(PositionText));
        NotifyTransportChange(ref _shownPlayButtonText, PlayButtonText, nameof(PlayButtonText));
        NotifyTransportChange(ref _shownExternalSync, IsExternalSync, nameof(IsExternalSync));
        NotifyTransportChange(ref _shownTransportEditable, IsTransportEditable, nameof(IsTransportEditable));
        NotifyTransportChange(ref _shownTempoEditable, IsTempoEditable, nameof(IsTempoEditable));
        NotifyTransportChange(ref _shownExternalSyncText, ExternalSyncText, nameof(ExternalSyncText));
    }

    /// <summary>読み込み中だったノードが本物になった: 設定欄を作り直して、ポートと接続を合わせる。</summary>
    void OnNodeLoaded(NodeLoadedEventArgs e)
    {
        if (Nodes.FirstOrDefault(n => n.Id == e.Id) is not { } vm) return;
        vm.Settings = NodeSettingsViewModel.Create(_session, vm.Model, OnNodeSettingsUpdated, Editors, _presets);
        vm.SyncPorts();
        SyncConnections();
        if (_session.GetNode(e.Id) is IPluginNode { Error: { } error }) Message = $"{vm.Model.Name}: {error}";
        else if (e.Removed.Count > 0) Message = string.Format(Strings.Status_PortsChanged, vm.Model.Name, e.Removed.Count);
        if (SelectedNode == vm) OnSelectedNodeChanged(vm);
    }

    void OnNodeSettingsUpdated(Guid id)
    {
        var node = Nodes.FirstOrDefault(n => n.Id == id);
        node?.SyncPorts();
        if (node is { IsComment: true }) node.SyncComment(); // 設定欄で、文・色・大きさを変えた
        SyncConnections();
        // 「読み込まない」を解除して本物のプラグインに入れ替わったとき、「別プロセスで動かす」の切り替えなどで
        // ノードが作り直されたときは、設定欄も新しいノードのものに作り直す (古い設定欄は、捨てたノードを指したままになる)
        var replaced = node?.Settings switch
        {
            BlockedPluginSettingsViewModel => _session.GetNode(id) is not BlockedPluginNode,
            PluginSettingsViewModel plugin => !ReferenceEquals(plugin.Node, _session.GetNode(id)),
            _ => false,
        };
        if (node != null && replaced)
        {
            node.Settings = NodeSettingsViewModel.Create(_session, node.Model, OnNodeSettingsUpdated, Editors, _presets);
            if (SelectedNode == node) OnSelectedNodeChanged(node);
            if (_session.GetNode(id) is IPluginNode { Error: { } error }) Message = $"{node.Model.Name}: {error}";
        }
    }

    /// <summary>セッションの接続に合わせて、接続線とコネクタの状態を作り直す。</summary>
    void SyncConnections()
    {
        Connections.Clear();
        foreach (var c in _session.Graph.Connections)
        {
            var source = Nodes.FirstOrDefault(n => n.Id == c.SourceNodeId)?.FindConnector(c.SourcePortId);
            var target = Nodes.FirstOrDefault(n => n.Id == c.TargetNodeId)?.FindConnector(c.TargetPortId);
            if (source != null && target != null) Connections.Add(new ConnectionViewModel(c, source, target));
        }
        foreach (var connector in Nodes.SelectMany(n => n.Inputs.Concat(n.Outputs)))
            connector.IsConnected = Connections.Any(c => c.Source == connector || c.Target == connector);
    }

    void RebuildAll()
    {
        var zOrders = Nodes.ToDictionary(n => n.Id, n => n.ZOrder);
        var nextZOrder = zOrders.Values.DefaultIfEmpty(-1).Max() + 1;
        Nodes.Clear();
        foreach (var model in _session.Graph.Nodes)
        {
            var vm = CreateNodeViewModel(model);
            vm.ZOrder = zOrders.TryGetValue(vm.Id, out var zOrder) ? zOrder : nextZOrder++;
            Nodes.Add(vm);
        }
        SyncConnections();
        SelectedNode = null;
    }

    // ---- エンジン ----

    [RelayCommand]
    void ToggleEngine()
    {
        if (_session.IsRunning) _session.Stop();
        else _session.Start();
    }

    /// <summary>鳴っている音をすべて止める (エンジンは止めない)。</summary>
    [RelayCommand]
    void Panic()
    {
        _session.Panic();
        Message = Strings.Status_PanicSent;
    }

    [RelayCommand]
    void OpenAudioSettings()
    {
        var vm = new AudioSettingsViewModel(_session.Settings, _session.GetOutputCapabilities);
        var window = new Views.AudioSettingsWindow { DataContext = vm, Owner = Application.Current.MainWindow };
        if (window.ShowDialog() != true) return;
        _session.ApplySettings(vm.ToSettings());
        _session.History.MarkModified();
    }

    bool CanOpenPluginSearchPaths() => !PluginBrowser.IsScanning;

    [RelayCommand(CanExecute = nameof(CanOpenPluginSearchPaths))]
    async Task OpenPluginSearchPaths()
    {
        var vm = new SearchPathsViewModel(_scanner);
        var window = new Views.SearchPathsWindow { DataContext = vm, Owner = Application.Current.MainWindow };
        if (window.ShowDialog() != true) return;
        vm.Apply(_scanner);
        // 変わらないプラグインはキャッシュを使うので速い。外したフォルダのプラグインは、これで一覧から消える
        await PluginBrowser.ScanAsync();
    }

    void RefreshStatus()
    {
        IsRunning = _session.IsRunning;
        RefreshTransport();
        string engineStatus;
        string? engineStatusToolTip = null;
        if (IsRunning)
        {
            var f = _session.Format;
            var blockMs = 1000.0 * f.MaxFrames / f.SampleRate;
            engineStatus = string.Format(Strings.Main_EngineRunning, _session.MasterDevice, f.SampleRate, _session.MasterSampleFormat ?? Strings.Main_EngineUnknownFormat, f.MaxFrames, blockMs, _session.Engine.Load * 100);
            engineStatusToolTip = string.Format(Strings.Main_EngineLoadToolTip, blockMs);
            if (_session.MidiInputLatencyMilliseconds is { } midiLatency) engineStatus += string.Format(Strings.Main_MidiInputLatency, midiLatency);
            if (_session.MidiInputLowLatencyRangeMilliseconds is { } lowRange)
                engineStatus += string.Format(Strings.Main_MidiInputLatencyLow, lowRange.Min, lowRange.Max);
        }
        else
        {
            engineStatus = Strings.Main_EngineStopped;
        }

        var loadingCount = _session.LoadingCount;
        if (loadingCount > 0) engineStatus += string.Format(Strings.Main_PluginsLoading, loadingCount);
        // 完成した文字列を一度だけ渡し、付加情報を組み立てる途中の値は通知しない。
        EngineStatus = engineStatus;
        EngineStatusToolTip = engineStatusToolTip;
        WarningStatus = _session.AudioWarning ?? "";
        var diagnostics = _session.Diagnostics.Snapshot();
        AudioDiagnosticStatus = diagnostics.Summary;
        AudioDiagnosticDetails = diagnostics.Details;

        var errors = new List<string>();
        if (_session.LastError != null) errors.Add(_session.LastError);
        errors.AddRange(_session.DeviceStatuses.Select(s => $"{s.Device}: {s.Error}"));
        var plan = _session.Engine.Plan;
        if (plan?.FailedNodeId is { } failed)
            errors.Add(string.Format(Strings.Status_NodeStopped, _session.Graph.FindNode(failed)?.Name, plan.FailureMessage));
        ErrorStatus = string.Join("  /  ", errors);
    }

    /// <summary>ログをファイルへ書くか (メニュー「オプション → ログを出力する」)。切り替えは設定のファイルにも覚える。</summary>
    public bool LogEnabled
    {
        get => AppLog.Enabled;
        set
        {
            if (AppLog.Enabled == value) return;
            AppLog.SetEnabled(value);
            OnPropertyChanged();
        }
    }

    [RelayCommand]
    void OpenLogFolder()
    {
        try
        {
            Directory.CreateDirectory(AppLog.LogDirectory);
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(AppLog.LogDirectory) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Message = string.Format(Strings.Message_LogFolderFailed, ex.Message);
        }
    }

    // 表示言語 (メニュー「オプション → 言語」)。選んだ値は覚えるだけで、反映は次の起動から
    UiLanguageSetting _language = UiLanguage.LoadSetting();

    public bool LanguageAuto { get => _language == UiLanguageSetting.Auto; set { if (value) SetLanguage(UiLanguageSetting.Auto); } }
    public bool LanguageJapanese { get => _language == UiLanguageSetting.Japanese; set { if (value) SetLanguage(UiLanguageSetting.Japanese); } }
    public bool LanguageEnglish { get => _language == UiLanguageSetting.English; set { if (value) SetLanguage(UiLanguageSetting.English); } }

    void SetLanguage(UiLanguageSetting setting)
    {
        if (_language != setting)
        {
            _language = setting;
            UiLanguage.SaveSetting(setting);
            // 案内は、切り替え先の言語で出す (今の言語が読めない人が選ぶこともあるので)
            var target = System.Globalization.CultureInfo.GetCultureInfo(UiLanguage.Resolve(setting, System.Globalization.CultureInfo.InstalledUICulture));
            Message = Strings.ResourceManager.GetString(nameof(Strings.Message_LanguageRestart), target) ?? Strings.Message_LanguageRestart;
        }
        // チェックを外す操作でも、選んでいる 1 つだけにチェックが付くように、3 つとも知らせ直す
        OnPropertyChanged(nameof(LanguageAuto));
        OnPropertyChanged(nameof(LanguageJapanese));
        OnPropertyChanged(nameof(LanguageEnglish));
    }

    public void Dispose()
    {
        _timer.Stop();
        Editors.CloseAll();
        _session.Dispose();
        // 正常に終了したので、自動保存はいらない
        try { _projectFiles.AutoSave.DeleteOwn(); }
        catch (IOException) { }
    }
}
