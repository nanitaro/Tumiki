// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Text.Json.Nodes;
using NAudio.SoundFile;
using NAudio.Wave;
using NAudio.CoreAudioApi;
using Tumiki.Audio.Session;
using Tumiki.Audio.Devices;
using Tumiki.Audio.Engine;
using Tumiki.Audio.Nodes;
using Tumiki.Core.Devices;

namespace Tumiki.Tests;

[Collection("Plugins")]
public sealed class FileRecordingOptionsTests : IDisposable
{
    readonly string _folder = Path.Combine(AppContext.BaseDirectory, "FileRecordingOptions-" + Guid.NewGuid().ToString("N"));
    public FileRecordingOptionsTests() => Directory.CreateDirectory(_folder);
    public void Dispose() => Directory.Delete(_folder, true);

    [Fact]
    public void 新規録音ノードの既定値はマスター追従で保存後も維持する()
    {
        using var session = new GraphSession();
        session.ApplySettings(new AudioSettings { BitDepth = AudioBitDepth.Pcm16, Dither = AudioDitherMode.None });
        var model = session.AddNode(FileRecorderNode.TypeId, 0, 0);
        var options = RecordingOptions.FromJson(model.Settings);
        Assert.True(options.FollowMasterBitDepth);
        Assert.True(options.FollowMasterDither);
        Assert.Equal(AudioBitDepth.Pcm16, FileAudioFormats.Resolve(options, session.RecordingMaster).BitDepth);
        Assert.Equal(AudioDitherMode.None, options.ResolveDither(session.RecordingMaster));
        using var restored = new GraphSession();
        Assert.Empty(restored.Load(session.Save()));
        var saved = RecordingOptions.FromJson(restored.Graph.FindNode(model.Id)!.Settings);
        Assert.Equal(options, saved);
        var explicitSettings = session.AddNode(FileRecorderNode.TypeId, 0, 0, new JsonObject
            { ["bitDepth"] = "Pcm24", ["dither"] = "Tpdf" });
        var explicitOptions = RecordingOptions.FromJson(explicitSettings.Settings);
        Assert.False(explicitOptions.FollowMasterBitDepth);
        Assert.False(explicitOptions.FollowMasterDither);
        Assert.Equal(AudioBitDepth.Pcm24, explicitOptions.BitDepth);
        Assert.Equal(AudioDitherMode.Tpdf, explicitOptions.Dither);
    }

    [Fact]
    public void MP3の未指定ビットレートは自動で明示した値は維持する()
    {
        var settings = new JsonObject { ["fileFormat"] = "Mp3" };
        var options = RecordingOptions.FromJson(settings);
        Assert.Equal(0, options.BitRate);
        Assert.Equal(FileEncoderBackend.SoundFile, FileAudioFormats.Resolve(options, 48000).Backend);
        settings["bitRate"] = 192000;
        options = RecordingOptions.FromJson(settings);
        Assert.Equal(192000, options.BitRate);
        Assert.Equal(FileEncoderBackend.MediaFoundation, FileAudioFormats.Resolve(options, 48000).Backend);
        settings.Remove("bitRate");
        settings["mp3Mode"] = "Cbr";
        Assert.Equal(192000, RecordingOptions.FromJson(settings).BitRate);
    }

    [Theory]
    [InlineData(RecordingFileFormat.Wav, AudioBitDepth.Pcm16, FileEncoderBackend.Wave, true)]
    [InlineData(RecordingFileFormat.Wav, AudioBitDepth.Pcm24, FileEncoderBackend.Wave, true)]
    [InlineData(RecordingFileFormat.Wav, AudioBitDepth.Pcm32, FileEncoderBackend.Wave, false)]
    [InlineData(RecordingFileFormat.Wav, AudioBitDepth.Float32, FileEncoderBackend.Wave, false)]
    [InlineData(RecordingFileFormat.Flac, AudioBitDepth.Pcm24, FileEncoderBackend.SoundFile, true)]
    [InlineData(RecordingFileFormat.Mp3, AudioBitDepth.Auto, FileEncoderBackend.MediaFoundation, true)]
    [InlineData(RecordingFileFormat.OggVorbis, AudioBitDepth.Auto, FileEncoderBackend.SoundFile, false)]
    [InlineData(RecordingFileFormat.Mp3, AudioBitDepth.Auto, FileEncoderBackend.SoundFile, false)]
    public void ディザが効く録音形式だけ選択欄を有効にする(RecordingFileFormat format, AudioBitDepth depth, FileEncoderBackend backend, bool applies)
    {
        // Media Foundation には 16bit PCM にしてから渡し、SoundFile の圧縮形式には float のまま渡す (RecordingFileWriter)。
        Assert.Equal(applies, new FileEncodingChoice(format, 48000, depth, 0, backend).AppliesDither);
    }

    [Fact]
    public void 追従とエンコード設定をJSONから復元できる()
    {
        var settings = new JsonObject { ["followMasterBitDepth"] = true, ["followMasterDither"] = true,
            ["flacCompressionLevel"] = 8, ["vorbisQuality"] = 7, ["mp3Mode"] = "Abr", ["mp3VbrQuality"] = 3 };
        var options = RecordingOptions.FromJson((JsonObject)JsonNode.Parse(settings.ToJsonString())!);
        Assert.True(options.FollowMasterBitDepth);
        Assert.True(options.FollowMasterDither);
        Assert.Equal(8, options.FlacCompressionLevel);
        Assert.Equal(7, options.VorbisQuality);
        Assert.Equal(Mp3EncodingMode.Abr, options.Mp3Mode);
        Assert.Equal(3, options.Mp3VbrQuality);
    }

    [Theory]
    [InlineData(AudioBitDepth.Float32, RecordingFileFormat.Wav, AudioBitDepth.Float32)]
    [InlineData(AudioBitDepth.Pcm16, RecordingFileFormat.Wav, AudioBitDepth.Pcm16)]
    [InlineData(AudioBitDepth.Pcm24, RecordingFileFormat.Wav, AudioBitDepth.Pcm24)]
    [InlineData(AudioBitDepth.Float32, RecordingFileFormat.Flac, AudioBitDepth.Pcm24)]
    [InlineData(AudioBitDepth.Pcm32, RecordingFileFormat.Flac, AudioBitDepth.Pcm24)]
    [InlineData(AudioBitDepth.Float32, RecordingFileFormat.Aiff, AudioBitDepth.Pcm32)]
    public void マスターの形式に追従し非対応時は対応する保存形式に変換する(AudioBitDepth masterDepth, RecordingFileFormat format, AudioBitDepth expected)
    {
        var master = new RecordingMasterSettings(96000, masterDepth, AudioDitherMode.Tpdf);
        var options = new RecordingOptions(format, FollowMasterBitDepth: true, FollowMasterDither: true);
        var choice = FileAudioFormats.Resolve(options, master);
        Assert.Equal(96000, choice.SampleRate);
        Assert.Equal(expected, choice.BitDepth);
        Assert.Equal(AudioDitherMode.Tpdf, options.ResolveDither(master));
        Assert.Equal(AudioDitherMode.None, options.ResolveDither(master with { Dither = AudioDitherMode.None }));
        Assert.Equal(AudioDitherMode.Auto, new RecordingOptions().ResolveDither(master));
    }

    [Fact]
    public void マスターの有効24bitとfloatを型で識別する()
    {
        Assert.Equal(AudioBitDepth.Pcm24, AudioSampleFormats.BitDepthOf(new WaveFormatExtensible(48000, 32, 2, false, 24, 3)));
        Assert.Equal(AudioBitDepth.Float32, AudioSampleFormats.BitDepthOf(WaveFormat.CreateIeeeFloatWaveFormat(48000, 2)));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(8)]
    public void FLAC圧縮レベルを指定しても音声は一致する(int level)
    {
        Assert.True(FileAudioFormats.CanSetFlacCompression);
        var options = new RecordingOptions(RecordingFileFormat.Flac, 48000, AudioBitDepth.Pcm24, FlacCompressionLevel: level);
        var choice = FileAudioFormats.Resolve(options, 48000);
        Assert.Equal(FileEncoderBackend.SoundFile, choice.Backend);
        var path = Path.Combine(_folder, "flac.flac");
        RecordingFileWriter.Write(path, choice, AudioDitherMode.None, new FileEncodingTests.FloatSource(48000, 0.125f));
        using var reader = new SoundFileReader(path);
        var samples = new float[96000];
        Assert.Equal(samples.Length, reader.Read(samples));
        Assert.All(samples.Where((_, i) => i % 2 == 0), s => Assert.Equal(0.125f, s));
        Assert.All(samples.Where((_, i) => i % 2 != 0), s => Assert.Equal(-0.125f, s));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(10)]
    public void Vorbis品質を指定して保存できる(int quality)
    {
        Assert.True(FileAudioFormats.CanSetVorbisQuality);
        var choice = FileAudioFormats.Resolve(new(RecordingFileFormat.OggVorbis, 48000, BitRate: 0, VorbisQuality: quality), 48000);
        var path = Path.Combine(_folder, "vorbis.ogg");
        RecordingFileWriter.Write(path, choice, AudioDitherMode.Auto, new FileEncodingTests.FloatSource(48000));
        using var reader = new AudioFileInput(path);
        var samples = new float[16000];
        Assert.True(reader.Samples.Read(samples) > 0);
        Assert.InRange(samples.Max(), 0.20f, 0.30f);
        Assert.Contains("kbps", reader.Description);
    }

    [Theory]
    [InlineData(24000)]
    [InlineData(64000)]
    [InlineData(512000)]
    public void Opusのビットレートを指定して保存できる(int bitrate)
    {
        Assert.True(FileAudioFormats.CanSetOpusBitRate);
        var choice = FileAudioFormats.Resolve(new(RecordingFileFormat.Opus, 48000, BitRate: bitrate), 48000);
        Assert.Equal(FileEncoderBackend.SoundFile, choice.Backend);
        using (var memory = new MemoryStream())
        using (var writer = new SoundFileWriter(memory, WaveFormat.CreateIeeeFloatWaveFormat(48000, 2), SoundFileMajorFormat.Opus, RecordingFileWriter.SoundOptions(choice)))
        {
            writer.WriteSamples(new float[9600]);
            Assert.Equal(bitrate, writer.CurrentBitRate);
        }
        var path = Path.Combine(_folder, "opus.opus");
        RecordingFileWriter.Write(path, choice, AudioDitherMode.Auto, new FileEncodingTests.FloatSource(48000));
        using var reader = new AudioFileInput(path);
        var samples = new float[16000];
        Assert.True(reader.Samples.Read(samples) > 0);
        Assert.InRange(samples.Max(), 0.15f, 0.35f);
        Assert.Contains("kbps", reader.Description);
    }

    [Theory]
    [InlineData(Mp3EncodingMode.Cbr, 192000, 2, SoundFileBitRateMode.Constant)]
    [InlineData(Mp3EncodingMode.Abr, 192000, 2, SoundFileBitRateMode.Average)]
    [InlineData(Mp3EncodingMode.Vbr, 0, 0, SoundFileBitRateMode.Variable)]
    [InlineData(Mp3EncodingMode.Vbr, 0, 9, SoundFileBitRateMode.Variable)]
    public void MP3はネイティブのモードを確認して保存する(Mp3EncodingMode mode, int bitrate, int quality, SoundFileBitRateMode nativeMode)
    {
        Assert.Contains(mode, FileAudioFormats.SupportedMp3Modes);
        var choice = FileAudioFormats.Resolve(new(RecordingFileFormat.Mp3, 0, BitRate: bitrate, Mp3Mode: mode, Mp3VbrQuality: quality), 96000);
        Assert.Equal(48000, choice.SampleRate);
        Assert.Equal(FileEncoderBackend.SoundFile, choice.Backend);
        using (var memory = new MemoryStream())
        using (var writer = new SoundFileWriter(memory, WaveFormat.CreateIeeeFloatWaveFormat(48000, 2), SoundFileMajorFormat.Mp3, RecordingFileWriter.SoundOptions(choice)))
        {
            Assert.Equal(nativeMode, writer.BitRateMode);
            writer.WriteSamples(new float[9600]);
            if (mode != Mp3EncodingMode.Vbr) Assert.Equal(bitrate, writer.CurrentBitRate);
        }
        var path = Path.Combine(_folder, "mp3.mp3");
        RecordingFileWriter.Write(path, choice, AudioDitherMode.Auto, new FileEncodingTests.FloatSource(96000));
        using var reader = new AudioFileReader(path);
        Assert.Equal(48000, reader.WaveFormat.SampleRate);
        var samples = new float[16384];
        Assert.True(reader.Read(samples) > 0);
        Assert.InRange(samples.Max(), 0.18f, 0.32f);
    }

    [Fact]
    [Trait("Category", "Hardware")]
    public void セッションとサブグラフにも実マスターの設定を渡す()
    {
        Assert.SkipUnless(Environment.GetEnvironmentVariable("TUMIKI_TEST_WASAPI_OUTPUT") == "1", "実機確認時のみ実行します");
        using var enumerator = new MMDeviceEnumerator();
        Assert.SkipUnless(enumerator.HasDefaultAudioEndpoint(DataFlow.Render, Role.Console), "既定の出力がありません");
        using var endpoint = enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Console);
        using var session = new GraphSession();
        session.ApplySettings(new AudioSettings { MasterDevice = new(AudioApi.WasapiShared, endpoint.ID, endpoint.FriendlyName),
            SampleRate = 48000, BitDepth = AudioBitDepth.Pcm16, Dither = AudioDitherMode.None });
        foreach (var grouped in new[] { false, true })
        {
            var path = Path.Combine(_folder, grouped ? "group.wav" : "session.wav");
            var model = session.AddNode(FileRecorderNode.TypeId, 0, 0, new JsonObject { ["path"] = path, ["armed"] = true,
                ["followTransport"] = false, ["followMasterBitDepth"] = true, ["followMasterDither"] = true });
            var graphNode = grouped ? session.Group([model.Id]) : model;
            Assert.True(session.Start(), session.LastError);
            Assert.Equal(new RecordingMasterSettings(48000, AudioBitDepth.Pcm16, AudioDitherMode.None), session.RecordingMaster);
            Assert.True(SpinWait.SpinUntil(() => File.Exists(path) && session.Engine.BlockCounter > 20, 5000), session.LastError);
            session.Stop();
            using (var reader = new WaveFileReader(path))
            {
                Assert.Equal(48000, reader.WaveFormat.SampleRate);
                Assert.Equal(16, reader.WaveFormat.BitsPerSample);
                var data = new byte[reader.Length];
                Assert.Equal(data.Length, reader.Read(data));
                Assert.All(data, b => Assert.Equal(0, b));
            }
            session.RemoveNode(graphNode.Id);
        }
    }

    [Fact]
    public void 録音中のマスター変更は次のテイクから反映する()
    {
        NodeFactoryContext.SampleRate = 48000;
        var settings = new JsonObject { ["path"] = Path.Combine(_folder, "master.wav"), ["armed"] = true,
            ["followTransport"] = false, ["followMasterBitDepth"] = true, ["followMasterDither"] = true };
        using var node = new FileRecorderNode(settings);
        node.SetMasterAudio(new(48000, AudioBitDepth.Pcm16, AudioDitherMode.None));
        var context = new ProcessContext(2, 0, 0, 0, 480) { Frames = 480, SampleRate = 48000 };
        for (int i = 0; i < 20; i++) node.Process(context);
        Assert.True(SpinWait.SpinUntil(() => node.FileInfo.Contains("16bit PCM"), 5000), node.Status);
        node.SetMasterAudio(new(96000, AudioBitDepth.Pcm24, AudioDitherMode.Tpdf));
        Assert.Contains("48000 Hz / 16bit PCM", node.FileInfo);
        node.OnEngineStopped();
        for (int i = 0; i < 20; i++) node.Process(context);
        node.OnEngineStopped();
        using var first = new WaveFileReader(Path.Combine(_folder, "master.wav"));
        using var second = new WaveFileReader(Path.Combine(_folder, "master_2.wav"));
        Assert.Equal(16, first.WaveFormat.BitsPerSample);
        Assert.Equal(48000, first.WaveFormat.SampleRate);
        Assert.Equal(24, second.WaveFormat.BitsPerSample);
        Assert.Equal(96000, second.WaveFormat.SampleRate);
        var bytes = new byte[first.Length];
        Assert.Equal(bytes.Length, first.Read(bytes));
        Assert.All(bytes, b => Assert.Equal(0, b));
        bytes = new byte[second.Length];
        Assert.Equal(bytes.Length, second.Read(bytes));
        Assert.Contains(bytes, b => b != 0);
    }
}
