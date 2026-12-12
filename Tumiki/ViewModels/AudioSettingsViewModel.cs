// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using Tumiki.Audio.Devices;
using Tumiki.Core.Devices;
using Tumiki.Resources;

namespace Tumiki.ViewModels;

/// <summary>オーディオ設定 (マスターデバイス、サンプルレート、ブロックの長さ)。</summary>
public sealed partial class AudioSettingsViewModel : ObservableObject
{
    static readonly int[] s_sampleRates = [44100, 48000, 88200, 96000, 176400, 192000];
    static readonly ApiItem<AudioBitDepth>[] s_bitDepths =
    [
        new(AudioBitDepth.Auto, Strings.Common_Auto),
        new(AudioBitDepth.Float32, "32bit float"),
        new(AudioBitDepth.Pcm32, "32bit PCM"),
        new(AudioBitDepth.Pcm24, "24bit PCM"),
        new(AudioBitDepth.Pcm16, "16bit PCM"),
    ];
    readonly Func<AudioDeviceRef?, IEnumerable<int>, AudioOutputCapabilities> _getCapabilities;
    AudioOutputCapabilities _capabilities = new([], 48000);
    bool _updating = true;

    public AudioSettingsViewModel(AudioSettings settings, Func<AudioDeviceRef?, IEnumerable<int>, AudioOutputCapabilities>? getCapabilities = null)
    {
        _getCapabilities = getCapabilities ?? AudioOutputCapabilities.Query;
        Apis = AudioDeviceCatalog.OutputApis.Select(a => new ApiItem<AudioApi>(a, ApiLabels.Of(a))).ToList();
        var master = settings.MasterDevice;
        SelectedApi = Apis.FirstOrDefault(a => a.Api == master?.Api) ?? Apis[0];
        SelectedDevice = Devices.FirstOrDefault(d => d.Ref?.Api == master?.Api && d.Ref?.Id == master?.Id) ?? Devices.FirstOrDefault();
        SampleRate = settings.SampleRate;
        SelectedBitDepth = s_bitDepths.FirstOrDefault(item => item.Api == settings.BitDepth) ?? s_bitDepths[0];
        // 古い設定の「自動」は TPDF と同じ動きなので、TPDF として見せる。
        _chosenDither = DitherModes.FirstOrDefault(item => item.Api == settings.Dither) ?? DitherModes[1];
        MuteDitherOnSilence = settings.MuteDitherOnSilence;
        UpdateDither();
        BlockSize = settings.BlockSize;
        LatencyMilliseconds = settings.LatencyMilliseconds;
        _updating = false;
        RefreshFormats(settings.SampleRate, settings.BitDepth);
    }

    public IReadOnlyList<ApiItem<AudioApi>> Apis { get; }

    public ObservableCollection<DeviceItem<AudioDeviceRef>> Devices { get; } = [];

    public ObservableCollection<int> SampleRates { get; } = [];

    public ObservableCollection<ApiItem<AudioBitDepth>> BitDepths { get; } = [s_bitDepths[0]];

    /// <summary>先頭は「なし」、2 番目は TPDF (古い設定の「自動」の見せ先) にしておく。</summary>
    public IReadOnlyList<ApiItem<AudioDitherMode>> DitherModes { get; } =
        DitherCatalog.Selectable.Select(mode => new ApiItem<AudioDitherMode>(mode, DitherCatalog.Label(mode))).ToList();

    /// <summary>入力がちょうど 0 の間は、ディザを止める。</summary>
    [ObservableProperty]
    public partial bool MuteDitherOnSilence { get; set; }

    /// <summary>選んだ方式が、いまのサンプルレートでは使えず TPDF になるときの案内。</summary>
    [ObservableProperty]
    public partial string DitherNote { get; set; } = "";

    /// <summary>利用者が選んだディザ。効かない深度の間は「なし」と見せるが、深度を戻したときに選択を戻せるよう、これを保存する。</summary>
    ApiItem<AudioDitherMode> _chosenDither;
    bool _showingDither;

    [ObservableProperty]
    public partial ApiItem<AudioDitherMode>? SelectedDither { get; set; }

    /// <summary>選んだビット深度でディザが効くか。効かなければ選択欄をグレーにする。</summary>
    [ObservableProperty]
    public partial bool IsDitherEnabled { get; set; } = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanApplySettings))]
    public partial ApiItem<AudioBitDepth>? SelectedBitDepth { get; set; }

    partial void OnSelectedBitDepthChanged(ApiItem<AudioBitDepth>? value) => UpdateDither();

    partial void OnSelectedDitherChanged(ApiItem<AudioDitherMode>? value)
    {
        if (!_showingDither && IsDitherEnabled && value != null) _chosenDither = value;
        UpdateDitherNote();
    }

    void UpdateDither()
    {
        IsDitherEnabled = DitherRules.AppliesTo(SelectedBitDepth?.Api ?? AudioBitDepth.Auto);
        _showingDither = true;
        try { SelectedDither = IsDitherEnabled ? _chosenDither : DitherModes[0]; }
        finally { _showingDither = false; }
        UpdateDitherNote();
    }

    // コンストラクタでサンプルレートを入れる時点では、まだディザを選んでいない。
    void UpdateDitherNote() => DitherNote = _chosenDither is not null && IsDitherEnabled && !DitherCatalog.IsAvailable(_chosenDither.Api, SampleRate)
        ? string.Format(Strings.AudioSettings_DitherFallback, DitherCatalog.Name(_chosenDither.Api), SampleRate)
        : "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanApplySettings))]
    public partial string FormatError { get; set; } = "";

    public bool CanApplySettings => FormatError.Length == 0 && SampleRates.Contains(SampleRate)
        && SelectedBitDepth != null && BitDepths.Contains(SelectedBitDepth);

    public IReadOnlyList<int> BlockSizes { get; } = [32, 64, 128, 256, 512, 1024, 2048];

    [ObservableProperty]
    public partial ApiItem<AudioApi>? SelectedApi { get; set; }

    [ObservableProperty]
    public partial DeviceItem<AudioDeviceRef>? SelectedDevice { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanApplySettings))]
    public partial int SampleRate { get; set; }

    [ObservableProperty]
    public partial int BlockSize { get; set; }

    [ObservableProperty]
    public partial int LatencyMilliseconds { get; set; }

    public bool IsAsio => SelectedApi?.Api == AudioApi.Asio;

    partial void OnSelectedApiChanged(ApiItem<AudioApi>? value)
    {
        var wasUpdating = _updating;
        _updating = true;
        try
        {
            Devices.Clear();
            if (value?.Api == AudioApi.WasapiShared) Devices.Add(new DeviceItem<AudioDeviceRef>(null, Strings.AudioSettings_DefaultDevice));
            if (value != null)
                foreach (var device in AudioDeviceCatalog.GetOutputs(value.Api)) Devices.Add(new DeviceItem<AudioDeviceRef>(device.Ref, device.Ref.Name));
            SelectedDevice = Devices.FirstOrDefault();
        }
        finally { _updating = wasUpdating; }
        OnPropertyChanged(nameof(IsAsio));
        if (!_updating) RefreshFormats(SampleRate, SelectedBitDepth?.Api ?? AudioBitDepth.Auto);
    }

    partial void OnSelectedDeviceChanged(DeviceItem<AudioDeviceRef>? value)
    {
        if (!_updating) RefreshFormats(SampleRate, SelectedBitDepth?.Api ?? AudioBitDepth.Auto);
    }

    partial void OnSampleRateChanged(int value)
    {
        UpdateDitherNote();
        if (_updating) return;
        _updating = true;
        try { RefreshBitDepths(SelectedBitDepth?.Api ?? AudioBitDepth.Auto); }
        finally { _updating = false; }
        OnPropertyChanged(nameof(CanApplySettings));
    }

    void RefreshFormats(int preferredRate, AudioBitDepth preferredDepth)
    {
        _updating = true;
        try
        {
            _capabilities = SelectedDevice == null
                ? new([], 48000, Strings.AudioSettings_NoOutputDevice)
                : _getCapabilities(SelectedDevice.Ref, s_sampleRates.Append(preferredRate).Where(rate => rate > 0));
            SampleRates.Clear();
            foreach (var rate in _capabilities.SampleRates) SampleRates.Add(rate);
            SampleRate = SampleRates.Contains(preferredRate) ? preferredRate
                : SampleRates.Contains(_capabilities.PreferredSampleRate) ? _capabilities.PreferredSampleRate : SampleRates.FirstOrDefault();
            FormatError = _capabilities.Error ?? (SampleRates.Count == 0 ? Strings.AudioSettings_NoFormats : "");
            RefreshBitDepths(preferredDepth);
        }
        catch (Exception ex)
        {
            SampleRates.Clear();
            SampleRate = 0;
            BitDepths.Clear();
            BitDepths.Add(s_bitDepths[0]);
            SelectedBitDepth = BitDepths[0];
            FormatError = string.Format(Strings.AudioSettings_FormatsFailed, ex.Message);
        }
        finally { _updating = false; }
        // 一覧を作り直すと、欄の選択は外れる (外れた空の値は int に戻せず、赤枠になる)。
        // 値が前と同じだと変更通知が出ず欄が空のまま残るので、ここで必ず知らせて選び直させる。
        OnPropertyChanged(nameof(SampleRate));
        OnPropertyChanged(nameof(CanApplySettings));
    }

    void RefreshBitDepths(AudioBitDepth preferred)
    {
        var available = _capabilities.GetBitDepths(SampleRate);
        BitDepths.Clear();
        foreach (var item in s_bitDepths.Where(item => available.Contains(item.Api))) BitDepths.Add(item);
        SelectedBitDepth = BitDepths.FirstOrDefault(item => item.Api == preferred) ?? BitDepths[0];
    }

    public AudioSettings ToSettings() => new()
    {
        MasterDevice = SelectedDevice?.Ref,
        SampleRate = SampleRate,
        BitDepth = SelectedBitDepth?.Api ?? AudioBitDepth.Auto,
        Dither = _chosenDither.Api,
        MuteDitherOnSilence = MuteDitherOnSilence,
        BlockSize = BlockSize,
        LatencyMilliseconds = Math.Clamp(LatencyMilliseconds, 3, 500),
    };
}
