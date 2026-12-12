// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Text.Json.Nodes;
using System.Runtime.InteropServices;
using NAudio.Wave;
using Tumiki.Audio.Devices;
using Tumiki.Audio.Diagnostics;
using Tumiki.Audio.Engine;
using Tumiki.Core.Devices;
using Tumiki.Core.Graph;
using Tumiki.Audio.Resources;

namespace Tumiki.Audio.Nodes;

/// <summary>
/// 選択した形式への録音。「録音する」を入れている間だけ録り、トランスポートに合わせる設定では、
/// トランスポートの再生中だけ録る。録った音は、別のスレッドでファイルへ書く。音が途切れたら (または録音を切ったら) ファイルを閉じ、
/// 次に録るときは、すでにあるファイルを上書きしないよう、名前に番号を付けた新しいファイルへ書く。
/// </summary>
public sealed class FileRecorderNode : IAudioNode, IEngineStopAwareNode, IMasterAudioAwareNode, IAudioDiagnosticsAwareNode
{
    public const string TypeId = "util.filerecorder";

    readonly AudioRingBuffer _ring;
    readonly Thread _writer;
    readonly AutoResetEvent _wake = new(false);
    readonly object _settingsLock = new();
    readonly ManualResetEventSlim _idle = new(true);
    RecordingOptions _options = new();
    RecordingMasterSettings? _master;
    int _recording;
    int _endTake;
    int _failed;
    string _fileInfo = Strings.File_NotRecording;
    string _recordingFileName = "";
    float[] _scratch = new float[16384 * 2];
    string _path = "";
    bool _armed;
    bool _followTransport;
    int _sampleRate;
    long _dropped;
    string _status = Strings.File_Stopped;
    volatile bool _disposed;

    public FileRecorderNode(JsonObject settings)
    {
        _sampleRate = NodeFactoryContext.SampleRate;
        _ring = new AudioRingBuffer(2, _sampleRate * 10);
        Apply(settings);
        _writer = new Thread(WriterLoop) { Name = "録音の書き込み", IsBackground = true };
        _writer.Start();
    }

    public IReadOnlyList<PortInfo> Ports { get; } = [PortInfo.AudioIn("in1", "L"), PortInfo.AudioIn("in2", "R")];

    /// <summary>録音の状態の説明 (画面の表示用)。</summary>
    public string Status => Volatile.Read(ref _status);
    public string FileInfo => Volatile.Read(ref _fileInfo);
    public bool IsRecording => Volatile.Read(ref _recording) != 0;
    public string RecordingFileName => Volatile.Read(ref _recordingFileName);
    public void SetMasterAudio(RecordingMasterSettings master) => Volatile.Write(ref _master, master);

    public void SetAudioDiagnostics(AudioDiagnostics diagnostics, string name)
    {
        _ring.ReportTrimming = false; // テイク終了やエラー後の意図的な破棄は異常として数えない。
        _ring.Diagnostics = diagnostics.Register(_ring, string.Format(Strings.Diag_SourceRecorder, name), Volatile.Read(ref _sampleRate));
    }

    /// <summary>書き込みが間に合わずに捨てたフレーム数。</summary>
    public long DroppedFrames => Interlocked.Read(ref _dropped);

    void Apply(JsonObject settings)
    {
        _options = RecordingOptions.FromJson(settings);
        Volatile.Write(ref _path, FileNodeSettings.GetPath(settings));
        Volatile.Write(ref _armed, FileNodeSettings.GetBool(settings, "armed", false));
        Volatile.Write(ref _followTransport, FileNodeSettings.GetBool(settings, "followTransport", true));
    }

    public bool TryApplySettings(JsonObject settings)
    {
        lock (_settingsLock)
        {
            var options = RecordingOptions.FromJson(settings);
            if (options != _options || FileNodeSettings.GetPath(settings) != _path ||
                (!_armed && FileNodeSettings.GetBool(settings, "armed", false))) Volatile.Write(ref _failed, 0);
            // 開いているテイクは WriterLoop のスナップショットを使う。境界で届いた変更も次のテイクから反映する。
            Apply(settings);
            if (!_armed) Interlocked.Exchange(ref _endTake, 1);
        }
        _wake.Set();
        return true;
    }

    public void Prepare(EngineFormat format)
    {
        if (_sampleRate != format.SampleRate) OnEngineStopped();
        if (_scratch.Length < format.MaxFrames * 2) _scratch = new float[format.MaxFrames * 2];
        Volatile.Write(ref _sampleRate, format.SampleRate);
    }

    public void Process(ProcessContext context)
    {
        if (Volatile.Read(ref _failed) != 0) return;
        if (!Volatile.Read(ref _armed) || (Volatile.Read(ref _followTransport) && !context.Transport.IsPlaying))
        {
            if (IsRecording) { Interlocked.Exchange(ref _endTake, 1); _wake.Set(); }
            return;
        }
        var frames = Math.Min(context.Frames, _scratch.Length / 2);
        var left = context.Input(0);
        var right = context.Input(1);
        for (int f = 0; f < frames; f++)
        {
            _scratch[f * 2] = left[f];
            _scratch[f * 2 + 1] = right[f];
        }
        var written = _ring.Write(_scratch.AsSpan(0, frames * 2));
        if (written < frames) Interlocked.Add(ref _dropped, frames - written);
        _wake.Set();
    }

    void WriterLoop()
    {
        var take = 0;
        while (true)
        {
            _wake.WaitOne(100);
            if (Volatile.Read(ref _failed) != 0) _ring.TrimTo(0);
            if (_ring.AvailableFrames == 0)
            {
                _idle.Set();
                if (_disposed) break;
                continue;
            }
            try
            {
                RecordingOptions options;
                RecordingMasterSettings master;
                string path;
                lock (_settingsLock)
                {
                    options = _options;
                    master = Volatile.Read(ref _master) ?? new(Volatile.Read(ref _sampleRate), AudioBitDepth.Float32, AudioDitherMode.Auto);
                    path = _path;
                    _idle.Reset();
                    Volatile.Write(ref _recording, 1);
                }
                if (path.Length == 0) throw new InvalidOperationException(Strings.File_NoFileSelected);
                var rate = Volatile.Read(ref _sampleRate);
                var choices = FileAudioFormats.StandardRates.Contains(master.SampleRate) ? FileAudioFormats.Choices : FileAudioFormats.Query([.. FileAudioFormats.StandardRates, master.SampleRate]);
                var choice = FileAudioFormats.Resolve(options, master, choices);
                // 状態は、ファイルを作る前に変える (ファイルができたのに「停止中」のまま見える瞬間を作らない)
                Volatile.Write(ref _status, Strings.File_Recording);
                var file = NextFile(Path.ChangeExtension(path, FileAudioFormats.Extension(choice.Format)), ref take);
                Volatile.Write(ref _fileInfo, choice.Description);
                Volatile.Write(ref _recordingFileName, Path.GetFileName(file));
                RecordingFileWriter.Write(file, choice, options.ResolveDither(master), new TakeSource(this, rate),
                    bitRate => Volatile.Write(ref _fileInfo, choice.Describe(bitRate)), options.ResolveMuteDitherOnSilence(master));
                Volatile.Write(ref _status, Strings.File_Stopped);
            }
            catch (Exception ex)
            {
                Volatile.Write(ref _failed, 1);
                _ring.TrimTo(0);
                Volatile.Write(ref _status, string.Format(Strings.File_CannotRecord, ex.Message));
            }
            finally
            {
                Volatile.Write(ref _fileInfo, Strings.File_NotRecording);
                Volatile.Write(ref _recordingFileName, "");
                Volatile.Write(ref _recording, 0);
                Interlocked.Exchange(ref _endTake, 0);
                _idle.Set();
            }
        }
    }

    sealed class TakeSource(FileRecorderNode node, int sampleRate) : IWaveProvider
    {
        public WaveFormat WaveFormat { get; } = WaveFormat.CreateIeeeFloatWaveFormat(sampleRate, 2);
        public int Read(Span<byte> buffer)
        {
            int idle = 0;
            while (true)
            {
                var frames = node._ring.Read(MemoryMarshal.Cast<byte, float>(buffer[..(buffer.Length / 8 * 8)]));
                if (frames > 0) return frames * 8;
                if (node._disposed || Volatile.Read(ref node._endTake) != 0 || ++idle >= 5) return 0;
                node._wake.WaitOne(100);
            }
        }
    }

    public void OnEngineStopped()
    {
        Interlocked.Exchange(ref _endTake, 1);
        _wake.Set();
        // エンジン停止後なので新しいデータは来ない。残りを書いてから次の Fs を受け入れる。
        while (IsRecording || _ring.AvailableFrames > 0) _idle.Wait(100);
        Interlocked.Exchange(ref _endTake, 0);
        Volatile.Write(ref _failed, 0);
    }

    /// <summary>まだないファイルの名前。1 回目は path そのもの、すでにあれば「名前_2」「名前_3」...</summary>
    static string NextFile(string path, ref int take)
    {
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
        var name = Path.GetFileNameWithoutExtension(path);
        var extension = Path.GetExtension(path);
        if (extension.Length == 0) extension = ".wav";
        while (true)
        {
            take++;
            var candidate = Path.Combine(directory ?? "", take == 1 ? name + extension : $"{name}_{take}{extension}");
            try
            {
                // 存在確認と作成を一体にし、別ノードの同時録音でも上書きしない。
                using var reservation = new FileStream(candidate, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
                return candidate;
            }
            catch (IOException) when (File.Exists(candidate)) { }
        }
    }

    public void Dispose()
    {
        _disposed = true;
        _wake.Set();
        _writer.Join();
        _wake.Dispose();
        _idle.Dispose();
    }
}
