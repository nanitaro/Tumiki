// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using NAudio.CoreAudioApi;
using NAudio.Wave;
using Tumiki.Core.Devices;
using Tumiki.Audio.Diagnostics;
using Tumiki.Audio.Resources;

namespace Tumiki.Audio.Devices.ProcessLoopback;

/// <summary>
/// WASAPI のプロセスループバック入力。Tumiki 以外の音、指定したウィンドウのプロセスの音、指定した実行ファイル名のプロセスの音を録る。
/// 対象は約 1 秒ごとに探し直す: まだ動いていなければ無音で待ち、見つかったら自動でつなぎ、プロセスが入れ替わったらつなぎ直す。
/// 実行ファイル名で複数の根が見つかったら、根ごとに録音して足し合わせる (ほとんどの場合は 1 つ)。
/// </summary>
internal sealed class ProcessLoopbackInputDevice : OpenAudioDevice
{
    const int Channels = 2;
    const int RefreshMilliseconds = 1000;
    const int MixerMilliseconds = 5;

    readonly ProcessLoopbackTarget _target;
    readonly DeviceOpenContext _ctx;
    // 録音の入口が複数のスレッドになりうるので (つなぎ直しの間は、古い録音と新しい録音が重なる)、リングへの書き込みは 1 つずつにする
    readonly object _writeLock = new();
    readonly ManualResetEventSlim _stop = new(false);
    readonly List<Capture> _captures = [];
    Thread? _tracker;
    Thread? _mixer;
    string _planKey = "";
    volatile string _info = Strings.Loopback_NotStarted;
    AudioDiagnostics? _diagnostics;

    public override void ConfigureDiagnostics(AudioDiagnostics diagnostics, int sampleRate)
    {
        base.ConfigureDiagnostics(diagnostics, sampleRate);
        _diagnostics = diagnostics;
    }

    public ProcessLoopbackInputDevice(AudioDeviceRef deviceRef, DeviceOpenContext ctx) : base(deviceRef)
    {
        _target = ProcessLoopbackTarget.TryParse(deviceRef.Id)
            ?? throw new InvalidOperationException($"プロセスループバックの対象を読めません: {deviceRef.Id}");
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041))
            throw new NotSupportedException("プロセスループバックは、Windows 10 2004 (build 19041) 以降で使えます");
        _ctx = ctx;
        Input = new InputBus(Channels, ctx.BlockSize, ctx.RingFrames) { MaxLatencyFrames = ctx.MaxLatencyFrames };
    }

    /// <summary>画面に出す状態 (待機中、録音中のプロセスの数、録音を始められなかった理由)。</summary>
    public override string? Info => _info;

    public override DeviceAudioFormat? InputFormat
    {
        get
        {
            lock (_captures) return _captures.FirstOrDefault(capture => capture.IsRunning)?.Format;
        }
    }

    public override void Start()
    {
        _tracker = new Thread(TrackLoop) { Name = "プロセスループバックの追跡", IsBackground = true };
        _tracker.Start();
    }

    void TrackLoop()
    {
        while (!_stop.IsSet)
        {
            try
            {
                Refresh();
            }
            catch (Exception ex)
            {
                _info = string.Format(Strings.Loopback_CannotFindTarget, ex.Message);
            }
            _stop.Wait(RefreshMilliseconds);
        }
    }

    /// <summary>対象を探し直して、録る対象が変わっていれば、録音を作り直す。</summary>
    void Refresh()
    {
        var processes = ProcessCatalog.Snapshot();
        var windows = _target.Kind == ProcessLoopbackKind.Window ? ProcessCatalog.EnumerateWindows(processes, Environment.ProcessId) : [];
        var plan = ProcessCatalog.Plan(_target, processes, windows, Environment.ProcessId);

        var key = $"{plan.Exclude}:{string.Join(",", plan.RootPids)}";
        lock (_captures)
        {
            // 録音が止まっていたら (対象のプロセスが終わった、など) 作り直す
            var healthy = _captures.Count > 0 && _captures.All(c => c.IsRunning);
            if (key == _planKey && (healthy || plan.IsWaiting)) return;
            DisposeCaptures();
            _planKey = key;
        }

        if (plan.IsWaiting)
        {
            _info = Strings.Loopback_TargetNotFound;
            return;
        }

        var created = new List<Capture>();
        string? failure = null;
        foreach (var pid in plan.RootPids)
        {
            try
            {
                created.Add(StartCapture(pid, plan.Exclude, plan.RootPids.Count > 1));
            }
            catch (Exception ex)
            {
                failure = ex.GetBaseException().Message;
            }
        }

        lock (_captures)
        {
            _captures.AddRange(created);
            // 全部を録れなかったときは、次の探し直しで、もう一度試す
            if (created.Count < plan.RootPids.Count) _planKey = "";
        }
        _info = created.Count == 0
            ? string.Format(Strings.Loopback_CannotStart, failure)
            : plan.Exclude ? Strings.Loopback_RecordingAll : string.Format(Strings.Loopback_RecordingTrees, created.Count);
        EnsureMixer(created.Count > 1);
    }

    Capture StartCapture(int pid, bool exclude, bool mixed)
    {
        var format = AudioSampleFormats.Create(_ctx.SampleRate, Channels, _ctx.BitDepth);
        var recorder = new WasapiRecorderBuilder()
            .WithProcessLoopback((uint)pid, exclude ? ProcessLoopbackMode.ExcludeTargetProcessTree : ProcessLoopbackMode.IncludeTargetProcessTree)
            .WithFormat(format)
            .WithBufferLength(Math.Max(20, _ctx.LatencyMilliseconds))
            .BuildAsync().GetAwaiter().GetResult();
        try
        {
            var actual = recorder.WaveFormat;
            var kind = SampleConverter.GetKind(actual);
            if (kind == SampleConverter.SampleKind.Unsupported || actual.Channels != Channels)
                throw new NotSupportedException($"対応していないサンプル形式です: {actual}");

            var capture = new Capture(recorder, mixed ? new AudioRingBuffer(Channels, _ctx.RingFrames) : null);
            if (capture.Ring is { } ring)
                ring.Diagnostics = _diagnostics?.Register(ring, string.Format(Strings.Diag_SourceLoopbackPid, Ref.Name, pid, Ref.Api), _ctx.SampleRate);
            var scratch = new float[_ctx.SampleRate * Channels];
            recorder.DataAvailable += (buffer, flags, _, _) =>
            {
                if ((flags & AudioClientBufferFlags.DataDiscontinuity) != 0)
                    DriverDiagnostics?.Record(AudioDiagnosticKind.Discontinuity);
                var n = SampleConverter.ToFloat(buffer, kind, scratch);
                var samples = scratch.AsSpan(0, n - n % Channels);
                if (capture.Ring != null) capture.Ring.Write(samples);
                else WriteToInput(samples);
            };
            recorder.RecordingStopped += (_, e) =>
            {
                capture.IsRunning = false;
                if (e.Exception != null) _info = string.Format(Strings.Loopback_Stopped, e.Exception.Message);
            };
            recorder.StartRecording();
            capture.IsRunning = true;
            return capture;
        }
        catch
        {
            recorder.Dispose();
            throw;
        }
    }

    void WriteToInput(ReadOnlySpan<float> interleaved)
    {
        lock (_writeLock) Input!.Ring.Write(interleaved);
    }

    // ---- 複数の根を足し合わせる ----

    void EnsureMixer(bool needed)
    {
        if (!needed || _mixer != null) return;
        _mixer = new Thread(MixLoop) { Name = "プロセスループバックのミキサー", IsBackground = true };
        _mixer.Start();
    }

    void MixLoop()
    {
        const int Chunk = 4096;
        var sum = new float[Chunk * Channels];
        var part = new float[Chunk * Channels];
        while (!_stop.Wait(MixerMilliseconds))
        {
            Capture[] captures;
            lock (_captures) captures = [.. _captures.Where(c => c.Ring != null)];
            if (captures.Length == 0) continue;

            while (true)
            {
                var frames = Math.Min(Chunk, captures.Max(c => c.Ring!.AvailableFrames));
                if (frames <= 0) break;
                Array.Clear(sum, 0, frames * Channels);
                foreach (var capture in captures)
                {
                    // 録音ごとに時計が違うので、読めた分だけを足す (足りない分は無音とみなす)
                    var available = Math.Min(frames, capture.Ring!.AvailableFrames);
                    if (available <= 0) continue;
                    capture.Ring.Read(part.AsSpan(0, available * Channels));
                    for (int i = 0; i < available * Channels; i++) sum[i] += part[i];
                }
                WriteToInput(sum.AsSpan(0, frames * Channels));
            }
        }
    }

    // ---- 終了 ----

    void DisposeCaptures()
    {
        foreach (var capture in _captures) capture.Dispose();
        _captures.Clear();
    }

    public override void Dispose()
    {
        _stop.Set();
        _tracker?.Join(3000);
        _mixer?.Join(1000);
        lock (_captures) DisposeCaptures();
        _stop.Dispose();
    }

    /// <summary>プロセスの木 1 つ分の録音。</summary>
    sealed class Capture(WasapiRecorder recorder, AudioRingBuffer? ring) : IDisposable
    {
        public DeviceAudioFormat Format { get; } = DeviceAudioFormat.FromWaveFormat(recorder.WaveFormat);

        public AudioRingBuffer? Ring { get; } = ring;

        public volatile bool IsRunning;

        public void Dispose()
        {
            IsRunning = false;
            try { recorder.StopRecording(); } catch { }
            recorder.Dispose();
        }
    }
}
