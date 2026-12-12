// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using Tumiki.Audio.Nodes;
using Tumiki.Core.Graph;

namespace Tumiki.ViewModels;

/// <summary>ノードのポート (Nodify のコネクタ)。</summary>
public sealed partial class ConnectorViewModel(NodeViewModel node, PortInfo port) : ObservableObject
{
    static readonly Brush s_audioBrush = Freeze(new SolidColorBrush(Color.FromRgb(0x4C, 0xC2, 0x7A)));
    static readonly Brush s_midiBrush = Freeze(new SolidColorBrush(Color.FromRgb(0xF0, 0x9A, 0x3E)));

    public NodeViewModel Node { get; } = node;

    public PortInfo Port { get; } = port;

    public string Title => Port.Name;

    public bool IsInput => Port.Direction == PortDirection.Input;

    public Brush Brush => KindBrush(Port.Kind);

    /// <summary>接続線をつなぐ位置 (Nodify が書き込む)。</summary>
    [ObservableProperty]
    public partial Point Anchor { get; set; }

    [ObservableProperty]
    public partial bool IsConnected { get; set; }

    public static Brush KindBrush(PortKind kind) => kind == PortKind.Audio ? s_audioBrush : s_midiBrush;

    static Brush Freeze(Brush b)
    {
        b.Freeze();
        return b;
    }
}

/// <summary>キャンバス上のノード。</summary>
public sealed partial class NodeViewModel : ObservableObject
{
    readonly Action<NodeViewModel> _onMoved;

    public NodeViewModel(NodeModel model, NodeSettingsViewModel? settings, Action<NodeViewModel> onMoved)
    {
        Model = model;
        Settings = settings;
        _onMoved = onMoved;
        Location = new Point(model.X, model.Y);
        SyncPorts();
    }

    public NodeModel Model { get; }

    public Guid Id => Model.Id;

    public string Title => Model.Name;

    // ---- コメント / 枠 (ポートのない、見た目だけのノード) ----

    public bool IsComment => Model.TypeId == CommentNode.TypeId;

    /// <summary>プラグインのノードか (右クリックの「別のプラグインに差し替え」を出す)。</summary>
    public bool IsPlugin => Tumiki.Plugins.PluginNodes.IsPluginType(Model.TypeId);

    /// <summary>枠の大きさ。枠の端をドラッグして変えると、画面から書き込まれる (確定は <see cref="ResizeCompleted"/>)。</summary>
    public Size Size
    {
        get
        {
            if (_liveSize is { } live) return live; // ドラッグの途中は、いま書き込まれた大きさを返す (設定の古い値に戻さない)
            var (width, height) = CommentNode.SizeOf(Model.Settings);
            return new Size(width, height);
        }
        set
        {
            _liveSize = value;
            OnPropertyChanged();
        }
    }

    Size? _liveSize;

    /// <summary>枠の中に出す文。</summary>
    public string Note => CommentNode.NoteOf(Model.Settings);

    /// <summary>枠の見出しの色。</summary>
    public Brush CommentBrush => ColorBrush(CommentNode.ColorOf(Model.Settings));

    int _zOrder;

    /// <summary>画面内の描画順。枠は、ほかのノードの後ろに固定する。プロジェクトには保存しない。</summary>
    public int ZOrder
    {
        get => IsComment ? -1 : _zOrder;
        internal set
        {
            if (!IsComment) SetProperty(ref _zOrder, value);
        }
    }

    /// <summary>枠の大きさを変え終わった (新しい大きさを、設定へ書いて、履歴に積むのは、画面の側)。</summary>
    public Action<NodeViewModel, Size>? Resized { get; set; }

    [CommunityToolkit.Mvvm.Input.RelayCommand]
    void ResizeCompleted(Size size)
    {
        // Nodify が渡す引数は変更前の大きさなので、使わない。ドラッグの途中に書き込まれた大きさ (なければ引数) を、確定値にする
        var final = _liveSize ?? size;
        _liveSize = null;
        Resized?.Invoke(this, final);
    }

    /// <summary>設定が変わったので、枠の見た目 (大きさ・文・色) を読み直す。</summary>
    public void SyncComment()
    {
        _liveSize = null;
        OnPropertyChanged(nameof(Size));
        OnPropertyChanged(nameof(Note));
        OnPropertyChanged(nameof(CommentBrush));
    }

    static Brush ColorBrush(string name) => name switch
    {
        "green" => Freeze(new SolidColorBrush(Color.FromRgb(0x3C, 0x8D, 0x5A))),
        "yellow" => Freeze(new SolidColorBrush(Color.FromRgb(0xB0, 0x8D, 0x1F))),
        "red" => Freeze(new SolidColorBrush(Color.FromRgb(0xA3, 0x3A, 0x3A))),
        "gray" => Freeze(new SolidColorBrush(Color.FromRgb(0x66, 0x66, 0x66))),
        _ => Freeze(new SolidColorBrush(Color.FromRgb(0x2F, 0x6F, 0xA8))),
    };

    static Brush Freeze(Brush b)
    {
        b.Freeze();
        return b;
    }

    /// <summary>右側の設定欄に出す内容。</summary>
    /// <summary>設定欄。プラグインは、読み込みが終わってから作り直すので、あとで入れ替わる。</summary>
    [ObservableProperty]
    public partial NodeSettingsViewModel? Settings { get; set; }

    /// <summary>右クリックの「エディタを開く」を出すか。読み込めていて、プラグインが自分の画面を持つときだけ。</summary>
    public bool CanOpenPluginEditor => Settings is PluginSettingsViewModel { IsLoaded: true, HasEditor: true };

    /// <summary>右クリックの「汎用エディタを開く」を出すか。読み込めたプラグインなら、エディタの有無によらず出す。</summary>
    public bool CanOpenGenericEditor => Settings is PluginSettingsViewModel { IsLoaded: true };

    // プラグインの設定欄は、読み込みが終わると作り直されるので、そのときにメニューの出し分けも読み直させる
    partial void OnSettingsChanged(NodeSettingsViewModel? value)
    {
        OnPropertyChanged(nameof(CanOpenPluginEditor));
        OnPropertyChanged(nameof(CanOpenGenericEditor));
    }

    public ObservableCollection<ConnectorViewModel> Inputs { get; } = [];

    public ObservableCollection<ConnectorViewModel> Outputs { get; } = [];

    [ObservableProperty]
    public partial Point Location { get; set; }

    /// <summary>キャンバスで選ばれているか (複数選べる。サブグラフにまとめるときに使う)。</summary>
    [ObservableProperty]
    public partial bool IsSelected { get; set; }

    partial void OnLocationChanged(Point value) => _onMoved(this);

    /// <summary>通常 / バイパス / ミュート (モデルの値を写して見せる。変えるのはセッション)。</summary>
    public NodeMode Mode => Model.Mode;

    public bool IsBypassed => Model.Mode == NodeMode.Bypass;

    public bool CanBypass => Model.CanBypass;

    public bool IsMuted => Model.Mode == NodeMode.Mute;

    /// <summary>見出しに出す印 (通常のときは空)。</summary>
    public string ModeBadge => Model.Mode switch
    {
        NodeMode.Bypass => "BYP",
        NodeMode.Mute => "MUTE",
        _ => "",
    };

    /// <summary>マスター出力の出力ノードか (見出しに印を出す)。</summary>
    public bool IsMasterOutput => Tumiki.Audio.Session.GraphSession.IsMasterOutput(Model);

    /// <summary>マスター入力の入力ノードか (見出しに印を出す)。設定だけで決める (マスターが ASIO かどうかは見ない)。</summary>
    public bool IsMasterInput => Model.TypeId == Tumiki.Audio.Nodes.AudioInputNode.TypeId && Tumiki.Audio.Nodes.AudioInputNode.IsMasterInput(Model.Settings);

    /// <summary>モデルの名前が変わったことを知らせる。</summary>
    public void SyncTitle() => OnPropertyChanged(nameof(Title));

    /// <summary>モデルのモードが変わったことを知らせる。</summary>
    public void SyncMode()
    {
        OnPropertyChanged(nameof(Mode));
        OnPropertyChanged(nameof(IsBypassed));
        OnPropertyChanged(nameof(IsMuted));
        OnPropertyChanged(nameof(ModeBadge));
    }

    /// <summary>モデルのポートに合わせてコネクタを作り直す (同じポートのコネクタは残す)。</summary>
    public void SyncPorts()
    {
        Sync(Inputs, Model.Inputs.ToList());
        Sync(Outputs, Model.Outputs.ToList());
        OnPropertyChanged(nameof(CanBypass));
        OnPropertyChanged(nameof(IsMasterOutput));
        OnPropertyChanged(nameof(IsMasterInput));
        SyncMode();
    }

    void Sync(ObservableCollection<ConnectorViewModel> list, List<PortInfo> ports)
    {
        for (int i = list.Count - 1; i >= 0; i--)
            if (!ports.Contains(list[i].Port)) list.RemoveAt(i);
        for (int i = 0; i < ports.Count; i++)
        {
            var existing = list.FirstOrDefault(c => c.Port == ports[i]);
            if (existing == null) list.Insert(i, new ConnectorViewModel(this, ports[i]));
            else if (list.IndexOf(existing) != i) list.Move(list.IndexOf(existing), i);
        }
    }

    public ConnectorViewModel? FindConnector(string portId) =>
        Inputs.FirstOrDefault(c => c.Port.Id == portId) ?? Outputs.FirstOrDefault(c => c.Port.Id == portId);
}

/// <summary>接続線。</summary>
public sealed partial class ConnectionViewModel : ObservableObject
{
    public ConnectionViewModel(ConnectionModel model, ConnectorViewModel source, ConnectorViewModel target)
    {
        Model = model;
        Source = source;
        Target = target;
        target.PropertyChanged += OnTargetPropertyChanged;
    }

    public ConnectionModel Model { get; }

    public ConnectorViewModel Source { get; }

    public ConnectorViewModel Target { get; }

    public Brush Brush => Source.Brush;

    /// <summary>グリップをドラッグ中か。</summary>
    [ObservableProperty]
    public partial bool IsDraggingTarget { get; set; }

    /// <summary>ドラッグ中のカーソル位置（図形座標）。</summary>
    [ObservableProperty]
    public partial Point DragTargetAnchor { get; set; }

    /// <summary>接続線の終点。ドラッグ中はカーソル位置、それ以外は Target.Anchor。</summary>
    public Point EffectiveTargetAnchor => IsDraggingTarget ? DragTargetAnchor : Target.Anchor;

    partial void OnIsDraggingTargetChanged(bool value) => OnPropertyChanged(nameof(EffectiveTargetAnchor));

    partial void OnDragTargetAnchorChanged(Point value) => OnPropertyChanged(nameof(EffectiveTargetAnchor));

    void OnTargetPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ConnectorViewModel.Anchor) && !IsDraggingTarget)
            OnPropertyChanged(nameof(EffectiveTargetAnchor));
    }
}

/// <summary>ドラッグ中の接続線 (Nodify の PendingConnection の DataContext)。</summary>
public sealed class PendingConnectionViewModel;
