// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Collections.ObjectModel;
using System.Text.Json.Nodes;
using CommunityToolkit.Mvvm.ComponentModel;
using Tumiki.Audio.Nodes;
using Tumiki.Audio.Session;
using Tumiki.Core.Graph;
using Tumiki.Audio.Devices;
using Tumiki.Audio.Devices.ProcessLoopback;
using Tumiki.Core.Devices;
using Tumiki.Resources;

namespace Tumiki.ViewModels;

/// <summary>オーディオ入力・出力ノードの設定。</summary>
public sealed partial class AudioIoSettingsViewModel : NodeSettingsViewModel
{
    readonly GraphSession _session;

    public AudioIoSettingsViewModel(GraphSession session, NodeModel model, Action<Guid> onUpdated, bool isOutput)
        : base(session, model, onUpdated)
    {
        _session = session;
        IsOutput = isOutput;
        Apis = (isOutput ? AudioDeviceCatalog.OutputApis : AudioDeviceCatalog.InputApis)
            .Select(a => new ApiItem<AudioApi>(a, ApiLabels.Of(a))).ToList();
        Load(() =>
        {
            Channels = NodeSettings.GetInt(Current, "channels", 2);
            FirstChannel = NodeSettings.GetInt(Current, "firstChannel", 0) + 1;
            // 出力ノードで device が null のものは、マスター出力 (オーディオ設定のデバイスへ出す)。
            // 入力ノードは、device が null だと「なし」なので、マスター入力は useMaster で持つ
            UseMaster = IsMasterSetting();
            if (!UseMaster) ShowSavedDevice();
        });
        Refresh();
    }

    /// <summary>API とデバイスの欄に、保存されているデバイスを出す。</summary>
    void ShowSavedDevice()
    {
        var device = NodeSettings.GetAudioDevice(Current);
        SelectedApi = Apis.FirstOrDefault(a => a.Api == device?.Api) ?? Apis[0];
        if (IsProcessLoopback) LoadProcessTarget(device);
        else
            SelectedDevice = Devices.FirstOrDefault(d => d.Ref?.Id == device?.Id && d.Ref?.Api == device?.Api)
                ?? (device == null ? Devices.FirstOrDefault() : AddMissing(device));
    }

    public bool IsOutput { get; }

    bool IsMasterSetting() => IsOutput ? NodeSettings.GetAudioDevice(Current) == null : AudioInputNode.IsMasterInput(Current);

    /// <summary>
    /// 「マスター出力」/「マスター入力」。オンの間は、API とデバイスの欄にオーディオ設定のマスターを見せ、変えられなくする。
    /// 保存は、出力が device = null、入力が useMaster = true。
    /// </summary>
    [ObservableProperty]
    public partial bool UseMaster { get; set; }

    /// <summary>
    /// 出力は常に出す。入力は、マスターが ASIO のとき (入力と出力を 1 つのドライバで開くので、マスターの入力を使える) だけ出す。
    /// ただし、オンのままマスターを変えたときに外せなくならないよう、オンの間は出したままにする。
    /// </summary>
    public bool IsMasterCheckVisible => IsOutput || UseMaster || _masterIsAsio;

    bool _masterIsAsio;

    public string MasterCheckLabel => IsOutput ? Strings.Settings_AudioIo_MasterOutput : Strings.Settings_AudioIo_MasterInput;

    public string MasterCheckToolTip => IsOutput
        ? Strings.Settings_AudioIo_MasterOutputHelp
        : Strings.Settings_AudioIo_MasterInputHelp;

    public bool IsDeviceEditable => !UseMaster;

    partial void OnUseMasterChanged(bool value)
    {
        OnPropertyChanged(nameof(IsDeviceEditable));
        OnPropertyChanged(nameof(IsMasterCheckVisible));
        if (value)
        {
            ShowMaster();
            if (IsLoading) return;
            if (!IsOutput)
            {
                Commit(s => s["useMaster"] = true);
                return;
            }
            // マスター出力は 1 つだけ。ほかのノードのチェックは外れる (設定欄を読み直させる)
            foreach (var id in _session.SetMasterOutput(Model.Id)) NotifyUpdated(id);
            NotifyUpdated(Model.Id);
        }
        // 取り消しなどで設定から外れたときは、保存されているデバイスを見せ直す
        else if (IsLoading) ShowSavedDevice();
        // 外したときは、欄に出ているマスターのデバイスを、そのまま個別の出力先・入力元にする (取り消し 1 回で戻るよう、1 回で書く)
        else if (!IsOutput)
            Commit(s =>
            {
                s.Remove("useMaster");
                // マスターが ASIO でなかったときは「なし」が出ているので、入力元はなしになる
                NodeSettings.Set(s, "device", SelectedDevice?.Ref);
            });
        else if (SelectedDevice?.Ref is { } device) Commit(s => NodeSettings.Set(s, "device", device));
    }

    /// <summary>マスターが ASIO かを調べ直し、変わったときだけチェックボックスの表示を知らせる。</summary>
    void UpdateMasterIsAsio()
    {
        var isAsio = _session.ResolveMasterDevice()?.Api == AudioApi.Asio;
        if (isAsio == _masterIsAsio) return;
        _masterIsAsio = isAsio;
        OnPropertyChanged(nameof(IsMasterCheckVisible));
    }

    /// <summary>API とデバイスの欄に、オーディオ設定のマスターを出す (UseMaster の間は、欄を変えても保存しない)。</summary>
    void ShowMaster()
    {
        var master = _session.ResolveMasterDevice();
        SelectedApi = Apis.FirstOrDefault(a => a.Api == master?.Api) ?? Apis[0];
        // 入力で、マスターが ASIO でなければ、マスターの入力はない (出力デバイスを入力の一覧に足すと紛らわしいので「なし」を見せる)
        if (!IsOutput && master?.Api != AudioApi.Asio)
        {
            SelectedDevice = Devices.FirstOrDefault();
            return;
        }
        SelectedDevice = Devices.FirstOrDefault(d => d.Ref?.Id == master?.Id && d.Ref?.Api == master?.Api)
            ?? (master == null ? Devices.FirstOrDefault() : AddMissing(master));
    }

    public string Header => IsOutput ? Strings.Settings_AudioIo_HeaderOutput : Strings.Settings_AudioIo_HeaderInput;

    public IReadOnlyList<ApiItem<AudioApi>> Apis { get; }

    public ObservableCollection<DeviceItem<AudioDeviceRef>> Devices { get; } = [];

    [ObservableProperty]
    public partial ApiItem<AudioApi>? SelectedApi { get; set; }

    [ObservableProperty]
    public partial DeviceItem<AudioDeviceRef>? SelectedDevice { get; set; }

    [ObservableProperty]
    public partial int Channels { get; set; }

    /// <summary>1 から数えた先頭チャンネル。</summary>
    [ObservableProperty]
    public partial int FirstChannel { get; set; }

    [ObservableProperty]
    public partial string DeviceInfo { get; set; } = "";

    partial void OnSelectedApiChanged(ApiItem<AudioApi>? value)
    {
        Devices.Clear();
        if (!IsOutput) Devices.Add(new DeviceItem<AudioDeviceRef>(null, Strings.Common_None));
        OnPropertyChanged(nameof(IsProcessLoopback));
        OnPropertyChanged(nameof(IsStandardDevice));
        if (value == null) return;
        var list = IsOutput ? AudioDeviceCatalog.GetOutputs(value.Api) : AudioDeviceCatalog.GetInputs(value.Api);
        foreach (var d in list) Devices.Add(new DeviceItem<AudioDeviceRef>(d.Ref, d.Channels > 0 ? $"{d.Ref.Name} ({d.Channels}ch)" : d.Ref.Name));
        // 出力は「マスター」の項目がないので、API を変えたら先頭のデバイスにする (選択が空のままだと、保存できない)
        if (IsOutput && !UseMaster) SelectedDevice = Devices.FirstOrDefault();
        if (IsProcessLoopback)
        {
            // はじめて選んだときは、既定の対象 (Tumiki 以外のすべて) にする
            SelectedTargetKind ??= TargetKinds[0];
            RefreshProcessLists();
            CommitTarget();
        }
    }

    // ---- WASAPI プロセスループバック (入力だけ) ----

    public bool IsProcessLoopback => SelectedApi?.Api == AudioApi.WasapiProcessLoopback;

    /// <summary>画面の、チャンネル数などの欄を出すか (プロセスループバックは 2ch 固定)。</summary>
    public bool IsStandardDevice => !IsProcessLoopback;

    public IReadOnlyList<ApiItem<ProcessLoopbackKind>> TargetKinds { get; } =
    [
        new(ProcessLoopbackKind.ExcludeSelf, Strings.Settings_AudioIo_TargetExcludeSelf),
        new(ProcessLoopbackKind.Window, Strings.Settings_AudioIo_TargetWindow),
        new(ProcessLoopbackKind.Executable, Strings.Settings_AudioIo_TargetExecutable),
    ];

    [ObservableProperty]
    public partial ApiItem<ProcessLoopbackKind>? SelectedTargetKind { get; set; }

    public bool IsWindowTarget => SelectedTargetKind?.Api == ProcessLoopbackKind.Window;

    public bool IsExecutableTarget => SelectedTargetKind?.Api == ProcessLoopbackKind.Executable;

    /// <summary>いま表示中のウィンドウの一覧。</summary>
    public ObservableCollection<WindowEntry> WindowChoices { get; } = [];

    [ObservableProperty]
    public partial WindowEntry? SelectedWindow { get; set; }

    /// <summary>実行中のプロセスの実行ファイル名の一覧 (重複なし)。</summary>
    public ObservableCollection<string> ExecutableChoices { get; } = [];

    [ObservableProperty]
    public partial string Executable { get; set; } = "";

    /// <summary>録音の状態 (待機中、録音中、始められない理由)。</summary>
    [ObservableProperty]
    public partial string ProcessStatus { get; set; } = "";

    partial void OnSelectedTargetKindChanged(ApiItem<ProcessLoopbackKind>? value)
    {
        OnPropertyChanged(nameof(IsWindowTarget));
        OnPropertyChanged(nameof(IsExecutableTarget));
        CommitTarget();
    }

    partial void OnSelectedWindowChanged(WindowEntry? value) => CommitTarget();

    partial void OnExecutableChanged(string value) => CommitTarget();

    [CommunityToolkit.Mvvm.Input.RelayCommand]
    void RefreshProcessLists()
    {
        var processes = ProcessCatalog.Snapshot();
        var selected = SelectedWindow;
        WindowChoices.Clear();
        foreach (var w in ProcessCatalog.EnumerateWindows(processes, Environment.ProcessId)) WindowChoices.Add(w);
        // 選んでいたウィンドウが、まだあれば選び直す (なければ、見つからないまま、保存された指定を残す)
        if (selected != null) SelectedWindow = WindowChoices.FirstOrDefault(w => w.Executable == selected.Executable && w.WindowClass == selected.WindowClass && w.Title == selected.Title) ?? selected;

        var names = processes.Where(p => p.Executable.Length > 0 && !ProcessCatalog.IsInTree(p.Pid, Environment.ProcessId, processes))
            .Select(p => p.Executable).Distinct().Order().ToList();
        ExecutableChoices.Clear();
        foreach (var name in names) ExecutableChoices.Add(name);
    }

    ProcessLoopbackTarget? BuildTarget() => SelectedTargetKind?.Api switch
    {
        ProcessLoopbackKind.Window => SelectedWindow is { } w ? ProcessLoopbackTarget.ForWindow(w.Executable, w.WindowClass, w.Title) : null,
        ProcessLoopbackKind.Executable => string.IsNullOrWhiteSpace(Executable) ? null : ProcessLoopbackTarget.ForExecutable(Executable),
        ProcessLoopbackKind.ExcludeSelf => ProcessLoopbackTarget.ExcludeSelf,
        _ => null,
    };

    void CommitTarget()
    {
        if (!IsProcessLoopback) return;
        var target = BuildTarget();
        Commit(s =>
        {
            NodeSettings.Set(s, "device", target?.ToDeviceRef());
            // プロセスループバックは、2ch 固定
            s["channels"] = 2;
            s["firstChannel"] = 0;
        });
    }

    /// <summary>保存された指定を、画面に読み込む。</summary>
    void LoadProcessTarget(AudioDeviceRef? device)
    {
        RefreshProcessLists();
        var target = ProcessLoopbackTarget.TryParse(device?.Id) ?? ProcessLoopbackTarget.ExcludeSelf;
        SelectedTargetKind = TargetKinds.First(k => k.Api == target.Kind);
        if (target.Kind == ProcessLoopbackKind.Window)
        {
            // 一覧にあれば、それを選ぶ。なければ (対象のアプリが動いていない)、保存された指定を、そのまま一覧に足して選ぶ
            var match = ProcessCatalog.FindWindow(target, [.. WindowChoices], -1);
            if (match == null || match.Title != target.Title)
            {
                match = new WindowEntry(0, 0, target.Executable, target.WindowClass, target.Title);
                WindowChoices.Insert(0, match);
            }
            SelectedWindow = match;
        }
        if (target.Kind == ProcessLoopbackKind.Executable) Executable = target.Executable;
    }

    public override void Refresh()
    {
        // ほかのノードをマスター出力にしたときや、取り消しで設定が変わったときのために、チェックを読み直す
        Load(() => UseMaster = IsMasterSetting());
        UpdateMasterIsAsio();
        if (!IsOutput && UseMaster)
        {
            DeviceInfo = MasterInputInfo();
            ShowMaster();
            return;
        }
        var device = NodeSettings.GetAudioDevice(Current);
        var format = _session.GetDeviceAudioFormat(device, IsOutput);
        DeviceInfo = format != null ? $"{format.SampleRate} Hz / {format.SampleFormat}"
            : _session.IsRunning ? Strings.Settings_AudioIo_FormatUnknownDevice : Strings.Settings_AudioIo_FormatUnknownEngine;
        if (IsOutput && format != null) DeviceInfo += string.Format(Strings.Settings_AudioIo_DitherSuffix, _session.GetDeviceOutputDither(device) ?? Strings.Settings_AudioIo_Unknown);
        // オーディオ設定でマスターが変わったときのために、見せているマスターを読み直す
        if (UseMaster) ShowMaster();
        if (!IsProcessLoopback) return;
        ProcessStatus = device == null ? Strings.Settings_AudioIo_NoTarget : _session.GetDeviceInfo(device) ?? (_session.IsRunning ? "" : Strings.Settings_AudioIo_StartsWithEngine);
    }

    /// <summary>マスター入力の状態。入力があるかは、ドライバを開くまで分からないので、動作中だけ判断する。</summary>
    string MasterInputInfo()
    {
        if (_session.ResolveMasterDevice() is not { Api: AudioApi.Asio } master) return Strings.Settings_AudioIo_MasterNotAsio;
        if (!_session.IsRunning) return Strings.Settings_AudioIo_FormatUnknownEngine;
        if (_session.MasterHasInput != true) return Strings.Settings_AudioIo_DriverNoInput;
        return _session.GetDeviceAudioFormat(master, isOutput: false) is { } format
            ? $"{format.SampleRate} Hz / {format.SampleFormat}" : Strings.Settings_AudioIo_FormatUnknownDevice;
    }

    DeviceItem<AudioDeviceRef> AddMissing(AudioDeviceRef device)
    {
        var item = new DeviceItem<AudioDeviceRef>(device, string.Format(Strings.Common_NotFoundSuffix, device.Name));
        Devices.Add(item);
        return item;
    }

    partial void OnSelectedDeviceChanged(DeviceItem<AudioDeviceRef>? value)
    {
        // マスター出力・マスター入力の表示のときと、出力で API を変えて一覧が空になったとき (null) は保存しない
        if (UseMaster || (IsOutput && value?.Ref == null)) return;
        Commit(s => NodeSettings.Set(s, "device", value?.Ref));
    }

    partial void OnChannelsChanged(int value) => Commit(s => s["channels"] = Math.Clamp(value, 1, 32));

    partial void OnFirstChannelChanged(int value) => Commit(s => s["firstChannel"] = Math.Max(0, value - 1));
}
