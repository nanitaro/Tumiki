// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Diagnostics.CodeAnalysis;
using System.Text.Json.Nodes;
using NAudio.Midi;
using NAudio.Sampler;
using NAudio.Sfz;
using Tumiki.Audio.Engine;
using Tumiki.Core.Graph;
using MidiMessage = Tumiki.Audio.Engine.MidiMessage;
using Tumiki.Audio.Resources;
using System.Globalization;

namespace Tumiki.Audio.Nodes;

/// <summary>SF2 / SFZ / 単一 WAV を MIDI で鳴らす、ステレオの音源。</summary>
public sealed class SoundFontNode : IAudioNode, IPanicAwareNode, IEngineStopAwareNode, ILargeMemoryNode
{
    public const string TypeId = "source.soundfont";
    public static string SizeLimitMessage => Strings.SoundFont_SizeLimit;
    public static IReadOnlyList<PortInfo> FixedPorts { get; } = Array.AsReadOnly<PortInfo>(
        [PortInfo.MidiIn("midi", "MIDI"), PortInfo.AudioOut("out1", "L"), PortInfo.AudioOut("out2", "R")]);
    static readonly string[] s_sourceKeys = ["path", Session.ProjectOpenCheck.PathBlockedKey, "maxVoices", "rootKey", "percussionChannel", "gsXgDrums", "channels"];

    readonly JsonObject _sourceSettings;
    readonly ControlChangeEvent _cc = new(0, 1, 0, 0);
    readonly PatchChangeEvent _program = new(0, 1, 0);
    readonly PitchWheelChangeEvent _pitch = new(0, 1, 8192);
    readonly ChannelAfterTouchEvent _pressure = new(0, 1, 0);
    Func<int, SamplerEngine>? _create;
    SamplerEngine? _sampler;
    float[] _buffer = new float[2048];
    float _gain;
    int _panic;
    int _initialize;
    int _activeVoiceCount;

    public SoundFontNode(JsonObject settings)
    {
        _sourceSettings = (JsonObject)settings.DeepClone();
        _gain = GainNode.DbToGain(NodeSettings.GetDouble(settings, "gainDb", 0));
        var path = settings["path"]?.GetValue<string>()?.Trim().Trim('"') ?? "";
        SourcePath = path;
        if (FileNodeSettings.IsPathBlocked(settings))
        {
            Error = FileNodeSettings.BlockedMessage(settings);
            return;
        }
        if (path.Length == 0) return;
        try
        {
            var voices = Math.Clamp(NodeSettings.GetInt(settings, "maxVoices", 64), 1, 1024);
            switch (Path.GetExtension(path).ToLowerInvariant())
            {
                case ".sf2":
                    using (var stream = File.OpenRead(path))
                    {
                        if (ExceedsSampleDataLimit(stream))
                        {
                            SizeLimitExceeded = true;
                            Error = SizeLimitMessage;
                            return;
                        }
                        stream.Position = 0;
                        var font = new NAudio.SoundFont.SoundFont(stream);
                        _create = rate => new SoundFontSampler(font, rate, voices)
                        {
                            PercussionChannel = Math.Clamp(NodeSettings.GetInt(settings, "percussionChannel", 9), -1, 15),
                            TreatGsXgDrumBanksAsPercussion = NodeSettings.GetBool(settings, "gsXgDrums", true),
                        };
                        FileInfo = string.Format(Strings.SoundFont_Sf2Info, font.Presets.Length);
                        Presets = Array.AsReadOnly(font.Presets.Select(p => new SoundFontPresetInfo(p.Bank, p.PatchNumber, p.Name ?? ""))
                            .OrderBy(p => p.Bank).ThenBy(p => p.Program).ToArray());
                        CatalogTitle = Strings.SoundFont_PresetList;
                        CatalogKind = SoundFontCatalogKind.Presets;
                    }
                    break;
                case ".sfz":
                    var instrument = SfzParser.ParseFile(path);
                    var loader = new ReportingSampleLoader(Path.GetDirectoryName(Path.GetFullPath(path))!);
                    _create = rate => new SfzSampler(instrument, loader, rate, voices);
                    _sampler = _create(NodeFactoryContext.SampleRate);
                    var count = ((SfzSampler)_sampler).RegionCount;
                    if (count == 0) throw new InvalidDataException(Strings.SoundFont_NoRegions);
                    Warning = loader.Missing.Count == 0 ? null : string.Format(Strings.SoundFont_MissingSamples, string.Join(Strings.SoundFont_ListSeparator, loader.Missing));
                    FileInfo = string.Format(Strings.SoundFont_SfzInfo, count);
                    Regions = Array.AsReadOnly(instrument.MapRegions().Select((region, i) => RegionInfo(region, i + 1, loader)).ToArray());
                    CatalogTitle = Strings.SoundFont_RegionList;
                    CatalogKind = SoundFontCatalogKind.Regions;
                    CatalogDescription = string.Format(Strings.SoundFont_RegionSummary, count, Regions.Count) +
                        (instrument.InitialControllerValues is { Count: > 0 } initial
                            ? Strings.SoundFont_InitialCc + string.Join(Strings.SoundFont_ListSeparator, initial.Select(cc => $"CC{cc.Controller}={cc.Value}")) : "");
                    break;
                case ".wav":
                    var sample = SingleSampleSampler.FromWaveFile(path,
                        Math.Clamp(NodeSettings.GetInt(settings, "rootKey", 60), 0, 127), NodeFactoryContext.SampleRate, voices).Instrument;
                    _create = rate => new SingleSampleSampler(sample, rate, voices);
                    FileInfo = Strings.SoundFont_WavInfo;
                    break;
                default:
                    throw new NotSupportedException(Strings.SoundFont_UnsupportedFile);
            }
            _sampler ??= _create(NodeFactoryContext.SampleRate);
            InitializePrograms(_sampler);
        }
        catch (Exception ex)
        {
            Error = ex.Message;
            _sampler = null;
            _create = null;
            Presets = [];
            Regions = [];
            CatalogTitle = "";
            CatalogKind = SoundFontCatalogKind.None;
        }
    }

    public IReadOnlyList<PortInfo> Ports => FixedPorts;
    public bool SupportsBypass => false;
    public string? Error { get; }
    public bool SizeLimitExceeded { get; }
    public string? Warning { get; }
    public string FileInfo { get; } = Strings.SoundFont_ChooseFile;
    /// <summary>音声処理側で集計した、直近のブロック終了時のボイス数。</summary>
    public int ActiveVoiceCount => Volatile.Read(ref _activeVoiceCount);
    public string SourcePath { get; }
    public string CatalogTitle { get; } = "";
    public SoundFontCatalogKind CatalogKind { get; }
    public string CatalogDescription { get; } = "";
    public IReadOnlyList<SoundFontPresetInfo> Presets { get; } = [];
    public IReadOnlyList<SoundFontRegionInfo> Regions { get; } = [];
    public bool HasCatalog => Error == null && CatalogKind != SoundFontCatalogKind.None;

    static SoundFontRegionInfo RegionInfo(SfzMappedRegion region, int number, ReportingSampleLoader loader)
    {
        var switches = new List<string>();
        if (region.KeyswitchLow >= 0 && region.KeyswitchHigh >= 0)
            switches.Add(string.Format(Strings.SoundFont_KeyswitchRange, region.KeyswitchLow, region.KeyswitchHigh));
        if (region.KeyswitchLast >= 0) switches.Add(string.Format(Strings.SoundFont_KeyswitchLast, region.KeyswitchLast));
        if (region.KeyswitchDefault >= 0) switches.Add(string.Format(Strings.SoundFont_KeyswitchDefault, region.KeyswitchDefault));
        var conditions = new List<string>();
        if (region.CcGates != null)
            conditions.AddRange(region.CcGates.Select(cc => $"CC{cc.Controller}={cc.Low}～{cc.High}"));
        if (region.OnCcTriggers != null)
            conditions.AddRange(region.OnCcTriggers.Select(cc => string.Format(Strings.SoundFont_CcTrigger, cc.Controller, cc.Low, cc.High)));
        if (region.SequenceLength > 1) conditions.Add(string.Format(Strings.SoundFont_Sequence, region.SequencePosition, region.SequenceLength));
        if (region.LowRandom != 0 || region.HighRandom != 1)
            conditions.Add(string.Format(CultureInfo.InvariantCulture, Strings.SoundFont_Random, region.LowRandom, region.HighRandom));
        if (region.Group != 0 || region.OffBy != 0) conditions.Add($"group={region.Group} / off_by={region.OffBy}");
        string status = region.Sample == null ? Strings.SoundFont_NoSample : region.HasEnd && region.End < 0 ? Strings.SoundFont_Disabled :
            loader.IsLoaded(region.Sample) ? Strings.SoundFont_SampleLoaded : Strings.SoundFont_SampleFailed;
        return new(number, region.Sample ?? "", region.LoKey, region.HiKey, region.LoVel, region.HiVel, region.PitchKeycenter,
            switches.Count == 0 ? "—" : string.Join(" / ", switches), region.Trigger.ToString(),
            conditions.Count == 0 ? "—" : string.Join(Strings.SoundFont_ListSeparator, conditions), status,
            string.Join("\n", region.Region.Opcodes.OrderBy(op => op.Key, StringComparer.Ordinal).Select(op => $"{op.Key}={op.Value}")));
    }

    // 大きな配列を確保する前に RIFF のヘッダーだけを調べる。
    // ファイル全体のサイズでは判定しない (制限は smpl / sm24 の各チャンク)。
    static bool ExceedsSampleDataLimit(Stream stream)
    {
        using var reader = new BinaryReader(stream, System.Text.Encoding.ASCII, leaveOpen: true);
        if (stream.Length < 12 || reader.ReadUInt32() != 0x46464952) return false; // RIFF
        long riffEnd = Math.Min(stream.Length, 8L + reader.ReadUInt32());
        if (reader.ReadUInt32() != 0x6b626673) return false; // sfbk
        while (stream.Position + 8 <= riffEnd)
        {
            uint id = reader.ReadUInt32(), size = reader.ReadUInt32();
            long end = stream.Position + size;
            if (id == 0x5453494c && size >= 4 && stream.Position + 4 <= stream.Length &&
                reader.ReadUInt32() == 0x61746473) // LIST sdta
            {
                long sampleEnd = Math.Min(end, stream.Length);
                while (stream.Position + 8 <= sampleEnd)
                {
                    uint sampleId = reader.ReadUInt32(), sampleSize = reader.ReadUInt32();
                    if ((sampleId == 0x6c706d73 || sampleId == 0x34326d73) && sampleSize > int.MaxValue) // smpl / sm24
                        return true;
                    long next = stream.Position + sampleSize + (sampleSize & 1);
                    if (next > sampleEnd) return false; // 壊れたファイルの診断は NAudio に任せる
                    stream.Position = next;
                }
            }
            long nextChunk = end + (size & 1);
            if (nextChunk > riffEnd) return false;
            stream.Position = nextChunk;
        }
        return false;
    }

    public bool TryApplySettings(JsonObject settings)
    {
        // ゲイン以外は、読み込み済みの音源を別スレッドで作り直す。
        if (!SameSourceSettings(_sourceSettings, settings)) return false;
        Volatile.Write(ref _gain, GainNode.DbToGain(NodeSettings.GetDouble(settings, "gainDb", 0)));
        return true;
    }

    internal static bool SameSourceSettings(JsonObject a, JsonObject b)
    {
        foreach (var key in s_sourceKeys)
            if (!JsonNode.DeepEquals(a[key], b[key])) return false;
        return true;
    }

    public void Prepare(EngineFormat format)
    {
        _buffer = new float[Math.Max(format.MaxFrames * 2, 2048)];
        if (_sampler != null && _sampler.WaveFormat.SampleRate != format.SampleRate)
        {
            // ファイルは読み直さず、デコード済みのサンプルから再構成する。
            _sampler = _create!(format.SampleRate);
            InitializePrograms(_sampler);
        }
        Silence();
        Interlocked.Exchange(ref _panic, 0);
    }

    void InitializePrograms(SamplerEngine sampler)
    {
        if (sampler is not SoundFontSampler || _sourceSettings["channels"] is not JsonArray channels) return;
        for (int ch = 0; ch < Math.Min(16, channels.Count); ch++)
        {
            if (channels[ch] is not JsonObject setting) continue;
            Cc(sampler, ch, 0, Math.Clamp(NodeSettings.GetInt(setting, "bank", 0), 0, 127));
            _program.Channel = ch + 1;
            _program.Patch = Math.Clamp(NodeSettings.GetInt(setting, "program", 0), 0, 127);
            sampler.ProcessMidiEvent(_program);
        }
    }

    public void Process(ProcessContext context)
    {
        context.Output(0).Clear();
        context.Output(1).Clear();
        if (_sampler == null) return;
        if (Interlocked.Exchange(ref _initialize, 0) != 0) Reset(restoreNodeSettings: true);
        if (Interlocked.Exchange(ref _panic, 0) != 0) Silence();
        var input = context.MidiInputs[0];
        input.SortByOffset();
        int position = 0;
        foreach (ref readonly var message in input.Messages)
        {
            int offset = Math.Clamp(message.Offset, 0, context.Frames);
            Render(context, position, offset - position);
            Dispatch(message, input);
            position = offset;
        }
        Render(context, position, context.Frames - position);
        Volatile.Write(ref _activeVoiceCount, _sampler.ActiveVoiceCount);
    }

    void Render(ProcessContext context, int start, int frames)
    {
        if (frames == 0) return;
        var audio = _buffer.AsSpan(0, frames * 2);
        _sampler!.Read(audio);
        var gain = Volatile.Read(ref _gain);
        for (int i = 0; i < frames; i++)
        {
            context.AudioOutputs[0][start + i] = audio[i * 2] * gain;
            context.AudioOutputs[1][start + i] = audio[i * 2 + 1] * gain;
        }
    }

    void Dispatch(in MidiMessage message, MidiBuffer input)
    {
        if (message.IsSysEx)
        {
            var data = input.GetSysEx(message);
            if (IsResetSysEx(data)) Reset(restoreNodeSettings: false);
            else if (_sampler is SoundFontSampler font && TryReadPartModeSysEx(data, out int part, out bool percussion))
                font.SetChannelPercussion(part, percussion);
            return;
        }
        if (message.Data1 > 127 || message.Data2 > 127) return;
        int channel = message.Channel;
        switch (message.Status & 0xf0)
        {
            case 0x80: _sampler!.NoteOff(channel, message.Data1); break;
            case 0x90:
                if (message.Data2 == 0) _sampler!.NoteOff(channel, message.Data1);
                else _sampler!.NoteOn(channel, message.Data1, message.Data2);
                break;
            case 0xb0: Cc(_sampler!, channel, message.Data1, message.Data2); break;
            case 0xc0:
                _program.Channel = channel + 1;
                _program.Patch = message.Data1;
                _sampler!.ProcessMidiEvent(_program);
                break;
            case 0xd0:
                _pressure.Channel = channel + 1;
                _pressure.AfterTouchPressure = message.Data1;
                _sampler!.ProcessMidiEvent(_pressure);
                break;
            case 0xe0:
                _pitch.Channel = channel + 1;
                _pitch.Pitch = message.Data1 | (message.Data2 << 7);
                _sampler!.ProcessMidiEvent(_pitch);
                break;
        }
    }

    internal static bool IsResetSysEx(ReadOnlySpan<byte> data) => MidiPartMode.IsResetSysEx(data);

    internal static bool TryReadPartModeSysEx(ReadOnlySpan<byte> data, out int channel, out bool percussion) =>
        MidiPartMode.TryReadPartModeSysEx(data, out channel, out percussion);

    /// <summary>UI から初期化する。動作中は次のブロック先頭で、停止中はその場で反映する。</summary>
    public void Initialize(bool engineRunning)
    {
        if (engineRunning) Interlocked.Exchange(ref _initialize, 1);
        else
        {
            Interlocked.Exchange(ref _initialize, 0);
            Reset(restoreNodeSettings: true);
        }
    }

    void Reset(bool restoreNodeSettings)
    {
        if (_sampler == null) return;
        _sampler.Reset(restoreNodeSettings);
        Volatile.Write(ref _activeVoiceCount, 0);
        if (_sampler is SoundFontSampler font)
        {
            font.PercussionChannel = restoreNodeSettings ? Math.Clamp(NodeSettings.GetInt(_sourceSettings, "percussionChannel", 9), -1, 15) : 9;
            font.TreatGsXgDrumBanksAsPercussion = restoreNodeSettings ? NodeSettings.GetBool(_sourceSettings, "gsXgDrums", true) : true;
        }
        if (restoreNodeSettings) InitializePrograms(_sampler);
    }

    void Cc(SamplerEngine sampler, int channel, int controller, int value)
    {
        _cc.Channel = channel + 1;
        _cc.Controller = (MidiController)controller;
        _cc.ControllerValue = value;
        sampler.ProcessMidiEvent(_cc);
    }

    // UI からは要求だけを渡す。停止済みの場合は、次の Prepare でも消す。
    public void Panic() => Interlocked.Exchange(ref _panic, 1);
    public void OnEngineStopped() { Silence(); Interlocked.Exchange(ref _panic, 0); }

    void Silence()
    {
        if (_sampler == null) return;
        for (int ch = 0; ch < 16; ch++)
        {
            Cc(_sampler, ch, 64, 0);
            Cc(_sampler, ch, 123, 0);
        }
        _sampler.AllSoundOff();
        // AllSoundOff は 5 ms のフェード。出力せず進めてから残響を消す。
        int remaining = _sampler.WaveFormat.SampleRate / 100;
        while (remaining > 0)
        {
            int frames = Math.Min(remaining, _buffer.Length / 2);
            _sampler.Read(_buffer.AsSpan(0, frames * 2));
            remaining -= frames;
        }
        _sampler.Reverb.Reset();
        _sampler.Chorus.Reset();
        Volatile.Write(ref _activeVoiceCount, _sampler.ActiveVoiceCount);
    }

    public void Dispose() { _sampler = null; _create = null; Volatile.Write(ref _activeVoiceCount, 0); }

    /// <summary>失敗した参照ファイルを記録し、サンプルレート変更時はデコード済みデータを再利用する。</summary>
    sealed class ReportingSampleLoader(string directory) : ISfzSampleLoader
    {
        readonly FileSfzSampleLoader _inner = new(directory);
        readonly Dictionary<string, (float[] Left, float[]? Right, int Rate, SampleLoop? Loop)> _cache = [];
        public HashSet<string> Missing { get; } = [];
        public bool IsLoaded(string path) => _cache.ContainsKey(path);

        public bool TryLoad(string path, [NotNullWhen(true)] out float[]? left, out float[]? right,
            out int sampleRate, out SampleLoop? embeddedLoop)
        {
            if (_cache.TryGetValue(path, out var cached))
            {
                (left, right, sampleRate, embeddedLoop) = cached;
                return true;
            }
            if (Missing.Contains(path))
            {
                left = right = null;
                sampleRate = 0;
                embeddedLoop = null;
                return false;
            }
            if (_inner.TryLoad(path, out left, out right, out sampleRate, out embeddedLoop))
            {
                _cache[path] = (left, right, sampleRate, embeddedLoop);
                return true;
            }
            Missing.Add(path);
            return false;
        }
    }
}
