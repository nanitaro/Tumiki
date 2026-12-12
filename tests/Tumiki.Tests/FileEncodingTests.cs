// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using NAudio.SoundFile;
using NAudio.Wave;
using Tumiki.Audio.Engine;
using Tumiki.Audio.Nodes;
using Tumiki.Core.Devices;

namespace Tumiki.Tests;

[Collection("Plugins")]
public sealed class FileEncodingTests : IDisposable
{
    readonly string _folder = Path.Combine(AppContext.BaseDirectory, "FileEncodingTests-" + Guid.NewGuid().ToString("N"));
    public FileEncodingTests() => Directory.CreateDirectory(_folder);
    public void Dispose() => Directory.Delete(_folder, true);

    [Fact]
    public void 古い録音設定はWAVのfloatを維持する()
    {
        Assert.Equal(new RecordingOptions(), RecordingOptions.FromJson(new JsonObject()));
        Assert.Throws<ArgumentException>(() => RecordingOptions.FromJson(new JsonObject { ["fileFormat"] = "unknown" }));
    }

    [Fact]
    public void ネイティブランタイムを同梱しFsも含めて対応判定する()
    {
        Assert.Contains("libsndfile", SoundFileCapabilities.LibraryVersion);
        Assert.True(SoundFileCapabilities.IsFormatSupported(SoundFileMajorFormat.Flac, SoundFileSubtype.Pcm24, 48000, 2));
        Assert.False(SoundFileCapabilities.IsFormatSupported(SoundFileMajorFormat.Opus, SoundFileSubtype.Default, 44100, 2));
        Assert.True(SoundFileCapabilities.IsFormatSupported(SoundFileMajorFormat.Opus, SoundFileSubtype.Default, 48000, 2));
        Assert.True(SoundFileCapabilities.IsFormatSupported(SoundFileMajorFormat.Mp3, SoundFileSubtype.Default, 48000, 2));
        foreach (var rate in new[] { 50000, 64000, 88200, 96000, 192000 })
            Assert.False(SoundFileCapabilities.IsFormatSupported(SoundFileMajorFormat.Mp3, SoundFileSubtype.Default, rate, 2));
    }

    [Fact]
    public void 標準を優先し不足分のみSoundFileを選び指定値を変えない()
    {
        var options = new RecordingOptions(RecordingFileFormat.Flac, 48000, AudioBitDepth.Pcm24, 0);
        FileEncodingChoice native = new(options.Format, 48000, options.BitDepth, 0, FileEncoderBackend.MediaFoundation);
        var fallback = native with { Backend = FileEncoderBackend.SoundFile };
        Assert.Equal(native, FileAudioFormats.Resolve(options, 48000, [fallback, native]));
        Assert.Equal(fallback, FileAudioFormats.Resolve(options, 48000, [fallback]));
        Assert.Throws<NotSupportedException>(() => FileAudioFormats.Resolve(options with { BitDepth = AudioBitDepth.Pcm32 }, 48000, [native, fallback]));
        var mp3 = new FileEncodingChoice(RecordingFileFormat.Mp3, 48000, AudioBitDepth.Auto, 192000, FileEncoderBackend.MediaFoundation);
        Assert.Throws<NotSupportedException>(() => FileAudioFormats.Resolve(new(RecordingFileFormat.Mp3, 48000, AudioBitDepth.Auto, 191000), 48000, [mp3]));
        Assert.Equal(mp3, FileAudioFormats.Resolve(new(RecordingFileFormat.Mp3, 0, AudioBitDepth.Auto, 192000), 96000, [mp3]));
    }

    [Theory]
    [InlineData(RecordingFileFormat.Wav, AudioBitDepth.Float32)]
    [InlineData(RecordingFileFormat.Wav, AudioBitDepth.Pcm16)]
    [InlineData(RecordingFileFormat.Wav, AudioBitDepth.Pcm24)]
    [InlineData(RecordingFileFormat.Wav, AudioBitDepth.Pcm32)]
    [InlineData(RecordingFileFormat.Aiff, AudioBitDepth.Pcm16)]
    [InlineData(RecordingFileFormat.Aiff, AudioBitDepth.Pcm24)]
    [InlineData(RecordingFileFormat.Aiff, AudioBitDepth.Pcm32)]
    [InlineData(RecordingFileFormat.Flac, AudioBitDepth.Pcm16)]
    [InlineData(RecordingFileFormat.Flac, AudioBitDepth.Pcm24)]
    public void 可逆形式の保存後に元形式とFsと深度を表示する(RecordingFileFormat format, AudioBitDepth depth)
    {
        var choice = FileAudioFormats.Resolve(new(format, 48000, depth, 0), 48000);
        var path = Path.Combine(_folder, "take" + FileAudioFormats.Extension(format));
        RecordingFileWriter.Write(path, choice, AudioDitherMode.None, new FloatSource(48000));
        using var reader = new AudioFileInput(path);
        Assert.Contains(FileAudioFormats.Label(format), reader.Description);
        Assert.Contains("48000 Hz", reader.Description);
        Assert.Contains(depth switch { AudioBitDepth.Float32 => "32bit float", AudioBitDepth.Pcm16 => "16bit PCM", AudioBitDepth.Pcm24 => "24bit PCM", _ => "32bit PCM" }, reader.Description);
        var samples = new float[2000];
        Assert.True(reader.Samples.Read(samples) > 0);
        Assert.InRange(samples.Max(), 0.24f, 0.26f);
        Assert.Equal(samples[40], -samples[41]);
    }

    [Theory]
    [InlineData(RecordingFileFormat.Flac, AudioBitDepth.Pcm16)]
    [InlineData(RecordingFileFormat.Flac, AudioBitDepth.Pcm24)]
    [InlineData(RecordingFileFormat.Caf, AudioBitDepth.Pcm32)]
    public void SoundFileでも量子化済みPCMを再量子化せず書き込む(RecordingFileFormat format, AudioBitDepth depth)
    {
        var choice = FileAudioFormats.Choices.First(c => c.Format == format && c.SampleRate == 48000 && c.BitDepth == depth && c.Backend == FileEncoderBackend.SoundFile);
        var path = Path.Combine(_folder, "sound" + FileAudioFormats.Extension(format));
        RecordingFileWriter.Write(path, choice, AudioDitherMode.None, new FloatSource(48000, constant: 0.125f));
        using var reader = new SoundFileReader(path);
        var samples = new float[1000];
        Assert.Equal(samples.Length, reader.Read(samples));
        Assert.All(samples.Where((_, i) => i % 2 == 0), v => Assert.Equal(0.125f, v));
        Assert.All(samples.Where((_, i) => i % 2 != 0), v => Assert.Equal(-0.125f, v));
    }

    [Theory]
    [InlineData(RecordingFileFormat.Mp3)]
    [InlineData(RecordingFileFormat.Aac)]
    [InlineData(RecordingFileFormat.M4a)]
    [InlineData(RecordingFileFormat.Wma)]
    [InlineData(RecordingFileFormat.OggVorbis)]
    [InlineData(RecordingFileFormat.Opus)]
    public void 圧縮形式を保存して再生側でも読み込める(RecordingFileFormat format)
    {
        var candidates = FileAudioFormats.Choices.Where(c => c.Format == format && c.SampleRate == 48000).OrderBy(c => c.Backend).ThenBy(c => Math.Abs(c.BitRate - 192000)).ToArray();
        Assert.NotEmpty(candidates);
        var choice = candidates[0];
        var path = Path.Combine(_folder, "compressed" + FileAudioFormats.Extension(format));
        long actualBitRate = 0;
        RecordingFileWriter.Write(path, choice, AudioDitherMode.Auto, new FloatSource(48000), rate => actualBitRate = rate);
        using var reader = new AudioFileInput(path);
        Assert.Contains("48000 Hz", reader.Description);
        Assert.Contains("kbps", reader.Description);
        Assert.DoesNotContain("ビット深度なし", reader.Description);
        if (choice.BitRate > 0 || actualBitRate > 0)
            Assert.Contains("kbps", choice.BitRate > 0 ? choice.Description : choice.Describe(actualBitRate));
        else
            Assert.Contains("ビットレート自動", choice.Description);
        var samples = new float[16384];
        Assert.True(reader.Samples.Read(samples) > 0);
        Assert.True(samples.Max() > 0.1f);
    }

    [Theory]
    [InlineData(88200, 192000)]
    [InlineData(96000, 192000)]
    [InlineData(192000, 192000)]
    [InlineData(96000, 0)]
    public void MP3は対応Fsのみを候補に出し高いエンジンFsを録音側で変換する(int engineRate, int bitRate)
    {
        var mp3 = FileAudioFormats.Choices.Where(c => c.Format == RecordingFileFormat.Mp3).ToArray();
        Assert.NotEmpty(mp3);
        Assert.All(mp3, c => Assert.Contains(c.SampleRate, new[] {8000,11025,12000,16000,22050,24000,32000,44100,48000}));
        var choice = FileAudioFormats.Resolve(new(RecordingFileFormat.Mp3, 0, AudioBitDepth.Auto, bitRate), engineRate);
        Assert.Equal(48000, choice.SampleRate);
        Assert.Equal(bitRate == 0 ? FileEncoderBackend.SoundFile : FileEncoderBackend.MediaFoundation, choice.Backend);
        var source = new FloatSource(engineRate);
        var path = Path.Combine(_folder, "downsampled.mp3");
        RecordingFileWriter.Write(path, choice, AudioDitherMode.Auto, source);
        Assert.Equal(engineRate, source.WaveFormat.SampleRate);
        using var reader = new AudioFileReader(path);
        Assert.Equal(48000, reader.WaveFormat.SampleRate);
        Assert.InRange(reader.TotalTime.TotalSeconds, 0.99, 1.1);
        var samples = new float[16384];
        Assert.True(reader.Read(samples) > 0);
        Assert.InRange(samples.Max(), 0.20f, 0.30f);
    }

    [Theory]
    [InlineData(192000, "192 kbps")]
    [InlineData(64032, "64.032 kbps")]
    public void 圧縮形式の録音表示は選択したビットレートを使う(int bitRate, string expected)
    {
        var choice = new FileEncodingChoice(RecordingFileFormat.Mp3, 48000, AudioBitDepth.Auto, bitRate, FileEncoderBackend.MediaFoundation);
        Assert.Equal($"MP3 / 48000 Hz / {expected}", choice.Description);
        Assert.Contains("約 128 kbps", choice.Describe(128000));
        Assert.Contains("ビットレート不明", choice.Describe(0));
    }

    [Theory]
    [InlineData(44100)]
    [InlineData(96000)]
    public void Fs変換しても録音時間と振幅を維持する(int rate)
    {
        var path = Path.Combine(_folder, "resampled.wav");
        var choice = FileAudioFormats.Resolve(new(SampleRate: rate), 48000);
        RecordingFileWriter.Write(path, choice, AudioDitherMode.Auto, new FloatSource(48000));
        using var reader = new WaveFileReader(path);
        Assert.Equal(rate, reader.WaveFormat.SampleRate);
        Assert.InRange(reader.TotalTime.TotalSeconds, 0.99, 1.01);
        var samples = new float[4096];
        Assert.True(reader.ToSampleProvider().Read(samples) > 0);
        Assert.InRange(samples.Max(), 0.24f, 0.26f);
    }

    [Theory]
    [InlineData(AudioBitDepth.Pcm16)]
    [InlineData(AudioBitDepth.Pcm24)]
    [InlineData(AudioBitDepth.Pcm32)]
    public void ディザーは有効16と24bitでのみ適用する(AudioBitDepth depth)
    {
        var path = Path.Combine(_folder, "dither.wav");
        var choice = FileAudioFormats.Resolve(new(SampleRate: 48000, BitDepth: depth), 48000);
        RecordingFileWriter.Write(path, choice, AudioDitherMode.Tpdf, new FloatSource(48000, constant: 0));
        using var reader = new WaveFileReader(path);
        var bytes = new byte[reader.Length];
        Assert.Equal(bytes.Length, reader.Read(bytes));
        if (depth == AudioBitDepth.Pcm32) Assert.All(bytes, b => Assert.Equal(0, b));
        else Assert.Contains(bytes, b => b != 0);
    }

    [Fact]
    public void エンジン停止で残りを保存して形式表示を解除し再開時にFsを変えられる()
    {
        NodeFactoryContext.SampleRate = 48000;
        var settings = new JsonObject { ["path"] = Path.Combine(_folder, "restart.wav"), ["armed"] = true, ["followTransport"] = false };
        using var node = new FileRecorderNode(settings);
        var context = new ProcessContext(2, 0, 0, 0, 480) { Frames = 480, SampleRate = 48000 };
        for (int i = 0; i < 20; i++) node.Process(context);
        Assert.True(SpinWait.SpinUntil(() => node.FileInfo.Contains("48000 Hz") && node.RecordingFileName.Length > 0, 5000), node.Status);
        Assert.Equal("restart.wav", node.RecordingFileName);
        node.OnEngineStopped();
        Assert.False(node.IsRecording);
        Assert.Equal("録音停止中", node.FileInfo);
        Assert.Equal("", node.RecordingFileName);
        node.Prepare(new EngineFormat(44100, 480));
        for (int i = 0; i < 20; i++) node.Process(context);
        node.OnEngineStopped();
        using var first = new WaveFileReader(Path.Combine(_folder, "restart.wav"));
        using var second = new WaveFileReader(Path.Combine(_folder, "restart_2.wav"));
        Assert.Equal(48000, first.WaveFormat.SampleRate);
        Assert.Equal(44100, second.WaveFormat.SampleRate);
        Assert.Equal(9600, second.Length / second.WaveFormat.BlockAlign);
    }

    [Fact]
    public void 破棄時にもリングの残りを保存し旧ファイルを上書きしない()
    {
        NodeFactoryContext.SampleRate = 48000;
        var path = Path.Combine(_folder, "drain.wav");
        File.WriteAllText(path, "keep");
        using (var node = new FileRecorderNode(new JsonObject { ["path"] = path, ["armed"] = true, ["followTransport"] = false }))
        {
            var context = new ProcessContext(2, 0, 0, 0, 480) { Frames = 480, SampleRate = 48000 };
            Array.Fill(context.AudioInputs[0], 0.25f);
            for (int i = 0; i < 100; i++) node.Process(context);
        }
        Assert.Equal("keep", File.ReadAllText(path));
        using var reader = new WaveFileReader(Path.Combine(_folder, "drain_2.wav"));
        Assert.Equal(48000, reader.Length / reader.WaveFormat.BlockAlign);
    }

    internal sealed class FloatSource(int rate, float? constant = null) : IWaveProvider
    {
        int _position;
        public WaveFormat WaveFormat { get; } = WaveFormat.CreateIeeeFloatWaveFormat(rate, 2);
        public int Read(Span<byte> buffer)
        {
            var frames = Math.Min(buffer.Length / 8, rate - _position);
            var floats = MemoryMarshal.Cast<byte, float>(buffer[..(frames * 8)]);
            for (int f = 0; f < frames; f++)
            {
                floats[f * 2] = constant ?? (0.25f * MathF.Sin(2 * MathF.PI * 440 * (_position + f) / rate));
                floats[f * 2 + 1] = -floats[f * 2];
            }
            _position += frames;
            return frames * 8;
        }
    }
}
