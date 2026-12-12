// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Collections.ObjectModel;
using System.Text.Json.Nodes;
using CommunityToolkit.Mvvm.ComponentModel;
using Tumiki.Audio.Nodes;
using Tumiki.Audio.Session;
using Tumiki.Core.Graph;
using Tumiki.Audio.Devices;
using Tumiki.Core.Devices;
using Tumiki.Resources;

namespace Tumiki.ViewModels;

public sealed partial class FileRecorderSettingsViewModel : RecordingSettingsViewModel
{
    readonly FileRecorderNode _node;
    readonly GraphSession _session;
    readonly IReadOnlyList<FileEncodingChoice> _choices;
    bool _updating;

    public FileRecorderSettingsViewModel(GraphSession session, NodeModel model, Action<Guid> onUpdated, FileRecorderNode node) : base(session, model, onUpdated)
    {
        _node = node;
        _session = session;
        var engineRate = session.IsRunning ? session.Format.SampleRate : session.Settings.SampleRate;
        _choices = FileAudioFormats.StandardRates.Contains(engineRate) ? FileAudioFormats.Choices
            : FileAudioFormats.Query([.. FileAudioFormats.StandardRates, engineRate]);
        Formats = _choices.Select(c => c.Format).Distinct().Select(f => new ApiItem<RecordingFileFormat>(f, FileAudioFormats.Label(f))).ToArray();
        SessionSampleRate = engineRate;
        _updating = true;
        Load(() =>
        {
            Path = Current["path"]?.GetValue<string>() ?? "";
            LoadRecordingTrigger();
            var options = RecordingOptions.FromJson(Current);
            SelectedFormat = Formats.FirstOrDefault(f => f.Api == options.Format);
            SelectedFlacCompression = FlacCompressionLevels.FirstOrDefault(c => c.Api == options.FlacCompressionLevel);
            SelectedVorbisQuality = VorbisQualities.FirstOrDefault(c => c.Api == options.VorbisQuality);
            SelectedMp3Mode = Mp3Modes.FirstOrDefault(c => c.Api == options.Mp3Mode);
            SelectedMp3VbrQuality = Mp3VbrQualities.FirstOrDefault(c => c.Api == options.Mp3VbrQuality) ?? Mp3VbrQualities.First(c => c.Api == 2);
            UpdateCandidates(options.SampleRate, options.FollowMasterBitDepth ? AudioBitDepth.Auto : options.BitDepth, options.BitRate);
            // 古い設定の「自動」は TPDF と同じ動きなので、TPDF として見せる。
            _chosenDither = DitherModes.FirstOrDefault(d => d.Api == (options.FollowMasterDither ? null : (AudioDitherMode?)options.Dither)) ?? DitherModes[2];
            _chosenMuteDither = options.MuteDitherOnSilence;
            try { _ = FileAudioFormats.Resolve(options, session.RecordingMaster, _choices); }
            catch (NotSupportedException ex) { FormatError = ex.Message; }
            UpdateDither();
        });
        _updating = false;
        Refresh();
    }

    public IReadOnlyList<ApiItem<RecordingFileFormat>> Formats { get; }
    public ObservableCollection<ApiItem<int>> SampleRates { get; } = [];
    public ObservableCollection<ApiItem<AudioBitDepth>> BitDepths { get; } = [];
    public ObservableCollection<ApiItem<int>> BitRates { get; } = [];
    /// <summary>[1] は「なし」、[2] は TPDF (古い設定の「自動」の見せ先) にしておく。</summary>
    public IReadOnlyList<ApiItem<AudioDitherMode?>> DitherModes { get; } =
        [new(null, Strings.Common_FollowMaster), .. DitherCatalog.Selectable.Select(mode => new ApiItem<AudioDitherMode?>(mode, DitherCatalog.Label(mode)))];

    /// <summary>利用者が選んだディザ。効かない形式の間は「なし」と見せるが、形式を戻したときに選択を戻せるよう、これを保存する。</summary>
    ApiItem<AudioDitherMode?> _chosenDither = null!;
    /// <summary>利用者が選んだ「無音のときは止める」。マスターに合わせる間はマスターの値を見せるが、保存するのはこちら。</summary>
    bool _chosenMuteDither;
    bool _showingDither;
    RecordingMasterSettings? _ditherMaster;

    /// <summary>今の録音形式でディザが効くか。効かなければ選択欄をグレーにする。</summary>
    [ObservableProperty] public partial bool IsDitherEnabled { get; set; } = true;

    [ObservableProperty] public partial bool MuteDitherOnSilence { get; set; }

    /// <summary>「無音のときは止める」を変えられるか (ディザが効き、マスターに合わせていないとき)。</summary>
    [ObservableProperty] public partial bool CanEditMuteDither { get; set; }

    /// <summary>選んだ方式が、録音のサンプルレートでは使えず TPDF になるときの案内。</summary>
    [ObservableProperty] public partial string DitherNote { get; set; } = "";

    /// <summary>
    /// 保存済みの設定と実際のマスターの形式から、書き出す形式を決めて、ディザが効くかを調べる。
    /// 形式が決まらないとき (対応しない組み合わせ) は、選べるままにしておく。
    /// </summary>
    void UpdateDither()
    {
        _ditherMaster = _session.RecordingMaster;
        int? fileRate = null;
        try
        {
            var choice = FileAudioFormats.Resolve(RecordingOptions.FromJson(Current), _ditherMaster, _choices);
            IsDitherEnabled = choice.AppliesDither;
            fileRate = choice.SampleRate;
        }
        catch (Exception ex) when (ex is NotSupportedException or ArgumentException) { IsDitherEnabled = true; }
        _showingDither = true;
        try
        {
            SelectedDither = IsDitherEnabled ? _chosenDither : DitherModes[1];
            CanEditMuteDither = IsDitherEnabled && _chosenDither.Api is not null;
            MuteDitherOnSilence = IsDitherEnabled && (_chosenDither.Api is null ? _ditherMaster.MuteDitherOnSilence : _chosenMuteDither);
        }
        finally { _showingDither = false; }
        var effective = _chosenDither.Api ?? _ditherMaster.Dither;
        DitherNote = IsDitherEnabled && fileRate is { } rate && !DitherCatalog.IsAvailable(effective, rate)
            ? string.Format(Strings.Settings_FileRecorder_DitherFallback, DitherCatalog.Name(effective), rate)
            : "";
    }

    partial void OnMuteDitherOnSilenceChanged(bool value)
    {
        if (_showingDither || !CanEditMuteDither) return;
        _chosenMuteDither = value;
        SaveFormat();
    }
    public IReadOnlyList<ApiItem<int?>> FlacCompressionLevels { get; } = [new(null, Strings.Common_Auto), .. Enumerable.Range(0, 9).Select(v => new ApiItem<int?>(v, v == 0 ? Strings.Settings_FileRecorder_FlacFast : v == 8 ? Strings.Settings_FileRecorder_FlacSmall : v.ToString()))];
    public IReadOnlyList<ApiItem<int?>> VorbisQualities { get; } = [new(null, Strings.Common_Auto), .. Enumerable.Range(0, 11).Select(v => new ApiItem<int?>(v, v == 0 ? Strings.Settings_FileRecorder_VorbisLow : v == 10 ? Strings.Settings_FileRecorder_VorbisHigh : v.ToString()))];
    public IReadOnlyList<ApiItem<Mp3EncodingMode>> Mp3Modes { get; } = [new(Mp3EncodingMode.Default, Strings.Common_Auto), .. FileAudioFormats.SupportedMp3Modes.Select(m => new ApiItem<Mp3EncodingMode>(m, m.ToString().ToUpperInvariant()))];
    public IReadOnlyList<ApiItem<int>> Mp3VbrQualities { get; } = Enumerable.Range(0, 10).Select(v => new ApiItem<int>(v, v == 0 ? Strings.Settings_FileRecorder_Mp3VbrBest : v == 9 ? Strings.Settings_FileRecorder_Mp3VbrWorst : v.ToString())).ToArray();
    [ObservableProperty] public partial ApiItem<int?>? SelectedFlacCompression { get; set; }
    [ObservableProperty] public partial ApiItem<int?>? SelectedVorbisQuality { get; set; }
    [ObservableProperty] public partial ApiItem<Mp3EncodingMode>? SelectedMp3Mode { get; set; }
    [ObservableProperty] public partial ApiItem<int>? SelectedMp3VbrQuality { get; set; }
    [ObservableProperty] public partial bool ShowFlacCompression { get; set; }
    [ObservableProperty] public partial bool ShowVorbisQuality { get; set; }
    [ObservableProperty] public partial bool ShowMp3Mode { get; set; }
    [ObservableProperty] public partial bool ShowMp3VbrQuality { get; set; }
    [ObservableProperty] public partial ApiItem<RecordingFileFormat>? SelectedFormat { get; set; }
    [ObservableProperty] public partial ApiItem<int>? SelectedSampleRate { get; set; }
    [ObservableProperty] public partial ApiItem<AudioBitDepth>? SelectedBitDepth { get; set; }
    [ObservableProperty] public partial ApiItem<int>? SelectedBitRate { get; set; }
    [ObservableProperty] public partial ApiItem<AudioDitherMode?>? SelectedDither { get; set; }
    [ObservableProperty] public partial string FileInfo { get; set; } = Strings.Settings_FileRecorder_NotRecording;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasRecordingFile))]
    public partial string RecordingFileName { get; set; } = "";
    public bool HasRecordingFile => RecordingFileName.Length > 0;
    [ObservableProperty] public partial bool ShowBitDepth { get; set; }
    [ObservableProperty] public partial bool ShowBitRate { get; set; }
    [ObservableProperty] public partial bool CanSelectBitRate { get; set; }
    [ObservableProperty] public partial bool CanConfigure { get; set; } = true;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanRecord))]
    public partial string FormatError { get; set; } = "";
    public bool CanRecord => RecordAlways || RecordWhilePlaying || FormatError.Length == 0;

    void UpdateCandidates(int rate, AudioBitDepth depth, int bitrate)
    {
        var candidates = _choices.Where(c => c.Format == SelectedFormat?.Api &&
            (c.Format != RecordingFileFormat.Mp3 || c.Mp3Mode == (SelectedMp3Mode?.Api ?? Mp3EncodingMode.Default)) &&
            (c.Format != RecordingFileFormat.Flac || SelectedFlacCompression?.Api is null || c.Backend == FileEncoderBackend.SoundFile)).ToArray();
        SampleRates.Clear();
        if (candidates.Length > 0) SampleRates.Add(new(0, Strings.Common_FollowMaster));
        foreach (var fs in candidates.Select(c => c.SampleRate).Distinct().Order()) SampleRates.Add(new(fs, $"{fs} Hz"));
        SelectedSampleRate = SampleRates.FirstOrDefault(r => r.Api == rate) ?? SampleRates.FirstOrDefault();
        var requestedRate = SelectedSampleRate?.Api ?? 0;
        bool lossy = SelectedFormat is { } selectedFormat && FileAudioFormats.IsLossy(selectedFormat.Api);
        var compatible = candidates.Where(c => lossy ? c.BitRate == bitrate : depth == AudioBitDepth.Auto || c.BitDepth == depth).ToArray();
        var rateCandidates = compatible.Length > 0 ? compatible : candidates;
        var actualRate = requestedRate == 0 ? rateCandidates.Select(c => c.SampleRate).OrderBy(r => Math.Abs((long)r - SessionSampleRate)).FirstOrDefault() : requestedRate;
        var atRate = candidates.Where(c => c.SampleRate == actualRate).ToArray();
        BitDepths.Clear();
        if (!lossy && atRate.Length > 0) BitDepths.Add(new(AudioBitDepth.Auto, Strings.Common_FollowMaster));
        foreach (var d in atRate.Select(c => c.BitDepth).Distinct().Order())
            BitDepths.Add(new(d, d switch { AudioBitDepth.Auto => Strings.Common_NotApplicable, AudioBitDepth.Float32 => "32bit float", AudioBitDepth.Pcm32 => "32bit PCM", AudioBitDepth.Pcm24 => "24bit PCM", _ => "16bit PCM" }));
        SelectedBitDepth = BitDepths.FirstOrDefault(d => d.Api == depth) ?? BitDepths.FirstOrDefault();
        BitRates.Clear();
        foreach (var b in atRate.Where(c => (!lossy && SelectedBitDepth?.Api == AudioBitDepth.Auto) || c.BitDepth == SelectedBitDepth?.Api).Select(c => c.BitRate).Distinct().Order())
            BitRates.Add(new(b, b == 0 ? (SelectedFormat is { } f && FileAudioFormats.IsLossy(f.Api) ? Strings.Settings_FileRecorder_BitRateAuto : Strings.Common_NotApplicable) : $"{b / 1000.0:0.###} kbps"));
        SelectedBitRate = BitRates.FirstOrDefault(b => b.Api == bitrate) ?? BitRates.OrderBy(b => Math.Abs((long)b.Api - bitrate)).FirstOrDefault();
        ShowBitDepth = BitDepths.Any(d => d.Api != AudioBitDepth.Auto);
        ShowMp3Mode = SelectedFormat?.Api == RecordingFileFormat.Mp3 && Mp3Modes.Count > 1;
        ShowMp3VbrQuality = ShowMp3Mode && SelectedMp3Mode?.Api == Mp3EncodingMode.Vbr;
        ShowFlacCompression = SelectedFormat?.Api == RecordingFileFormat.Flac && FileAudioFormats.CanSetFlacCompression;
        ShowVorbisQuality = SelectedFormat?.Api == RecordingFileFormat.OggVorbis && FileAudioFormats.CanSetVorbisQuality;
        ShowBitRate = lossy && BitRates.Count > 0 && !ShowMp3VbrQuality;
        CanSelectBitRate = BitRates.Any(b => b.Api > 0);
        FormatError = candidates.Length == 0 ? Strings.Settings_FileRecorder_FormatUnavailable : "";
    }

    int SessionSampleRate { get; set; } = NodeFactoryContext.SampleRate;

    void SelectionChanged(bool formatChanged = false)
    {
        if (_updating || _node.IsRecording) return;
        _updating = true;
        try
        {
            var bitrate = SelectedBitRate?.Api ?? 192000;
            if (formatChanged && SelectedFormat?.Api == RecordingFileFormat.Mp3 && SelectedMp3Mode?.Api == Mp3EncodingMode.Default)
                bitrate = 0;
            else if (formatChanged && bitrate == 0 && SelectedFormat is { } selected && FileAudioFormats.IsLossy(selected.Api))
                bitrate = 192000;
            UpdateCandidates(SelectedSampleRate?.Api ?? 0, SelectedBitDepth?.Api ?? AudioBitDepth.Float32, bitrate);
            if (Path.Length > 0 && SelectedFormat is { } f) Path = System.IO.Path.ChangeExtension(Path, FileAudioFormats.Extension(f.Api));
        }
        finally { _updating = false; }
        SaveFormat();
    }
    void SaveFormat()
    {
        if (_updating || _node.IsRecording || SelectedFormat is null || SelectedSampleRate is null || SelectedBitDepth is null || SelectedBitRate is null) return;
        Commit(s =>
        {
            s["path"] = Path;
            s["fileFormat"] = SelectedFormat.Api.ToString();
            s["sampleRate"] = SelectedSampleRate.Api;
            s["bitDepth"] = SelectedBitDepth.Api.ToString();
            s["bitRate"] = SelectedBitRate.Api;
            // 「なし」と見せているだけの間も、利用者が選んだ値を残す。
            s["dither"] = (_chosenDither.Api ?? AudioDitherMode.Tpdf).ToString();
            s["followMasterBitDepth"] = SelectedBitDepth.Api == AudioBitDepth.Auto && SelectedFormat is { } f && !FileAudioFormats.IsLossy(f.Api);
            s["followMasterDither"] = _chosenDither.Api is null;
            s["muteDitherOnSilence"] = _chosenMuteDither;
            s["flacCompressionLevel"] = JsonValue.Create(SelectedFlacCompression?.Api);
            s["vorbisQuality"] = JsonValue.Create(SelectedVorbisQuality?.Api);
            s["mp3Mode"] = (SelectedMp3Mode?.Api ?? Mp3EncodingMode.Default).ToString();
            s["mp3VbrQuality"] = SelectedMp3VbrQuality?.Api ?? 2;
        });
        UpdateDither();
    }
    partial void OnSelectedFormatChanged(ApiItem<RecordingFileFormat>? value) => SelectionChanged(formatChanged: true);
    partial void OnSelectedSampleRateChanged(ApiItem<int>? value) => SelectionChanged();
    partial void OnSelectedBitDepthChanged(ApiItem<AudioBitDepth>? value) => SelectionChanged();
    partial void OnSelectedBitRateChanged(ApiItem<int>? value) => SaveFormat();
    partial void OnSelectedDitherChanged(ApiItem<AudioDitherMode?>? value)
    {
        if (_showingDither || !IsDitherEnabled || value is null) return;
        _chosenDither = value;
        SaveFormat();
    }
    partial void OnSelectedFlacCompressionChanged(ApiItem<int?>? value) => SelectionChanged();
    partial void OnSelectedVorbisQualityChanged(ApiItem<int?>? value) => SaveFormat();
    partial void OnSelectedMp3ModeChanged(ApiItem<Mp3EncodingMode>? value) => SelectionChanged(formatChanged: true);
    partial void OnSelectedMp3VbrQualityChanged(ApiItem<int>? value) => SaveFormat();

    [ObservableProperty]
    public partial string Path { get; set; } = "";

    [ObservableProperty]
    public partial string Status { get; set; } = "";

    partial void OnPathChanged(string value)
    {
        if (!_updating && !_node.IsRecording) Commit(s => ProjectOpenCheck.SetPath(s, value.Trim().Trim('"')));
    }

    protected override void OnRecordingTriggerChanged() => OnPropertyChanged(nameof(CanRecord));

    [CommunityToolkit.Mvvm.Input.RelayCommand]
    void Browse()
    {
        if (SelectedFormat is null) return;
        var extension = FileAudioFormats.Extension(SelectedFormat.Api);
        var dialog = new Microsoft.Win32.SaveFileDialog { ClientGuid = FileDialogClientGuids.FileRecorderBrowse, Filter = $"{string.Format(Strings.Settings_FileRecorder_SaveFilter, SelectedFormat.Label)}|*{extension}", DefaultExt = extension, OverwritePrompt = false };
        if (dialog.ShowDialog() != true) return;
        // 同じファイルを選び直したときも、「安全に開く」で付けた読まない印を消す (値が変わらないと OnPathChanged が呼ばれないため)
        if (Path == dialog.FileName) { if (!_updating && !_node.IsRecording) Commit(s => ProjectOpenCheck.SetPath(s, Path)); }
        else Path = dialog.FileName;
    }

    public override void Refresh()
    {
        Status = _node.DroppedFrames > 0 ? string.Format(Strings.Settings_FileRecorder_DroppedFrames, _node.Status, _node.DroppedFrames) : _node.Status;
        FileInfo = _node.FileInfo;
        CanConfigure = !_node.IsRecording;
        RecordingFileName = _node.RecordingFileName;
        var rate = _session.RecordingMaster.SampleRate;
        if (rate != SessionSampleRate && CanConfigure)
        {
            SessionSampleRate = rate;
            _updating = true;
            try { UpdateCandidates(SelectedSampleRate?.Api ?? 0, SelectedBitDepth?.Api ?? AudioBitDepth.Float32, SelectedBitRate?.Api ?? 0); }
            finally { _updating = false; }
            // 動作中 Fs が変わっても保存済みの指定値を別の値で置き換えない。
            try { _ = FileAudioFormats.Resolve(RecordingOptions.FromJson(Current), _session.RecordingMaster, _choices); }
            catch (NotSupportedException ex) { FormatError = ex.Message; }
        }
        // エンジンの開始などで実際のマスターの形式が変わると、「マスターに合わせる」の深度も変わる。
        if (CanConfigure && _session.RecordingMaster != _ditherMaster) UpdateDither();
    }
}
