// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Diagnostics;
using System.Runtime.CompilerServices;
using Tumiki.Audio.Resources;

namespace Tumiki.Audio.Diagnostics;

public enum AudioDiagnosticKind { Underflow, Overflow, LatencyTrim, ProcessingOverrun, Discontinuity, Resync, MidiLate, MidiOverflow, NotificationTimeout }

/// <summary>開始ごとの診断。登録と表示用スナップショットだけがロックを使い、音声処理では固定カウンターのみ更新する。</summary>
public sealed class AudioDiagnostics
{
    readonly ConditionalWeakTable<object, AudioDiagnosticSource> _owners = new();
    readonly List<AudioDiagnosticSource> _sources = [];
    long _started;
    long _warmupEnd;
    int _running;

    public void Start(TimeSpan? warmup = null)
    {
        _started = Stopwatch.GetTimestamp();
        _warmupEnd = _started + (long)((warmup ?? TimeSpan.FromMilliseconds(500)).TotalSeconds * Stopwatch.Frequency);
        Volatile.Write(ref _running, 1);
    }

    public void Stop() => Volatile.Write(ref _running, 0);
    internal bool Running => Volatile.Read(ref _running) != 0;
    internal bool IsStartup(long timestamp) => timestamp < _warmupEnd;

    public AudioDiagnosticSource Register(object owner, string name, int sampleRate)
    {
        lock (_sources)
        {
            if (!_owners.TryGetValue(owner, out var source))
            {
                source = new(this, name, sampleRate);
                _owners.Add(owner, source);
                _sources.Add(source);
            }
            return source;
        }
    }

    public AudioDiagnosticSnapshot Snapshot()
    {
        lock (_sources)
        {
            return new(_sources.SelectMany(s => s.Snapshot(_started)).ToArray());
        }
    }
}

public sealed class AudioDiagnosticSource
{
    sealed class Counter
    {
        public long Count, StartupCount, Frames, LastTimestamp, LastFrames, MaxProcessingTicks, MaxFrames, NotificationGapTicks;
        public int Available, Capacity;
    }

    readonly AudioDiagnostics _session;
    readonly string _name;
    readonly int _sampleRate;
    readonly Counter[] _counters = Enum.GetValues<AudioDiagnosticKind>().Select(_ => new Counter()).ToArray();

    internal AudioDiagnosticSource(AudioDiagnostics session, string name, int sampleRate)
        => (_session, _name, _sampleRate) = (session, name, sampleRate);

    public void Record(AudioDiagnosticKind kind, int frames = 0, int available = -1, int capacity = -1, long processingTicks = 0)
    {
        if (!_session.Running) return;
        var now = Stopwatch.GetTimestamp();
        var counter = _counters[(int)kind];
        if (_session.IsStartup(now))
        {
            Interlocked.Increment(ref counter.StartupCount);
            return;
        }
        Interlocked.Add(ref counter.Frames, frames);
        ObserveMaximum(ref counter.MaxFrames, frames);
        Volatile.Write(ref counter.LastFrames, frames);
        Volatile.Write(ref counter.Available, available);
        Volatile.Write(ref counter.Capacity, capacity);
        Volatile.Write(ref counter.LastTimestamp, now);
        ObserveProcessingTicks(processingTicks);
        Interlocked.Increment(ref counter.Count);
    }

    public void ObserveProcessingTicks(long ticks)
    {
        if (!_session.Running) return;
        ObserveMaximum(ref _counters[(int)AudioDiagnosticKind.ProcessingOverrun].MaxProcessingTicks, ticks);
    }

    public void RecordNotificationTimeout(TimeSpan sinceLastNotification)
    {
        if (!_session.Running) return;
        Volatile.Write(ref _counters[(int)AudioDiagnosticKind.NotificationTimeout].NotificationGapTicks,
            sinceLastNotification.Ticks);
        Record(AudioDiagnosticKind.NotificationTimeout);
    }

    static void ObserveMaximum(ref long maximum, long value)
    {
        long previous;
        do { previous = Volatile.Read(ref maximum); if (value <= previous) return; }
        while (Interlocked.CompareExchange(ref maximum, value, previous) != previous);
    }

    internal IEnumerable<AudioDiagnosticEntry> Snapshot(long started)
    {
        for (int i = 0; i < _counters.Length; i++)
        {
            var counter = _counters[i];
            var count = Interlocked.Read(ref counter.Count);
            var startup = Interlocked.Read(ref counter.StartupCount);
            var maximum = Interlocked.Read(ref counter.MaxProcessingTicks);
            if (count == 0 && startup == 0 && maximum == 0) continue;
            var timestamp = Volatile.Read(ref counter.LastTimestamp);
            yield return new(_name, (AudioDiagnosticKind)i, _sampleRate, count, startup,
                Interlocked.Read(ref counter.Frames), Volatile.Read(ref counter.LastFrames),
                Volatile.Read(ref counter.Available), Volatile.Read(ref counter.Capacity),
                timestamp == 0 ? TimeSpan.Zero : TimeSpan.FromSeconds((double)(timestamp - started) / Stopwatch.Frequency),
                1000.0 * maximum / Stopwatch.Frequency, Interlocked.Read(ref counter.MaxFrames),
                TimeSpan.FromTicks(Volatile.Read(ref counter.NotificationGapTicks)).TotalMilliseconds);
        }
    }
}

public sealed record AudioDiagnosticEntry(string Source, AudioDiagnosticKind Kind, int SampleRate,
    long Count, long StartupCount, long Frames, long LastFrames, int Available, int Capacity,
    TimeSpan LastElapsed, double MaxProcessingMilliseconds, long MaxFrames = 0, double NotificationGapMilliseconds = 0)
{
    public string KindLabel => Kind switch
    {
        AudioDiagnosticKind.Underflow => Strings.Diag_Underflow,
        AudioDiagnosticKind.Overflow => Strings.Diag_Overflow,
        AudioDiagnosticKind.LatencyTrim => Strings.Diag_LatencyTrim,
        AudioDiagnosticKind.ProcessingOverrun => Strings.Diag_ProcessingOverrun,
        AudioDiagnosticKind.Discontinuity => Strings.Diag_Discontinuity,
        AudioDiagnosticKind.MidiLate => Strings.Diag_MidiLate,
        AudioDiagnosticKind.MidiOverflow => Strings.Diag_MidiOverflow,
        AudioDiagnosticKind.NotificationTimeout => Strings.Diag_NotificationTimeout,
        _ => Strings.Diag_DriverResync,
    };
    public string LastFrameDescription => LastFrames > 0 ? string.Format(Strings.Diag_LastFrames, LastFrames, 1000.0 * LastFrames / SampleRate) : "";
    public string ElapsedText => $"{(int)LastElapsed.TotalHours:00}:{LastElapsed.Minutes:00}:{LastElapsed.Seconds:00}.{LastElapsed.Milliseconds:000}";
}

public sealed record AudioDiagnosticSnapshot(IReadOnlyList<AudioDiagnosticEntry> Entries)
{
    public long Count => Entries.Sum(e => e.Count);
    public long StartupCount => Entries.Sum(e => e.StartupCount);
    public string Summary
    {
        get
        {
            var latest = Entries.Where(e => e.Count > 0).MaxBy(e => e.LastElapsed);
            if (latest == null) return StartupCount == 0 ? "" : string.Format(Strings.Diag_StartupOnly, StartupCount);
            var timeout = Entries.FirstOrDefault(e => e.Kind == AudioDiagnosticKind.NotificationTimeout && e.Count > 0);
            var advice = timeout == null ? "" : string.Format(Strings.Diag_TimeoutAdvice, timeout.Source);
            return advice + string.Format(Strings.Diag_Summary, Count, latest.Source, latest.KindLabel, latest.LastFrameDescription, latest.ElapsedText);
        }
    }
    public string Details => string.Join(Environment.NewLine,
        new[] { string.Format(Strings.Diag_DetailsHeader, Count, StartupCount),
            Strings.Diag_DetailsNote1,
            Strings.Diag_DetailsNote2,
            Strings.Diag_DetailsNote3 }
        .Concat(Entries.Select(e => string.Format(Strings.Diag_EntryLine, e.Source, e.KindLabel, e.Count, e.StartupCount)
            + (e.Frames > 0 ? string.Format(Strings.Diag_EntryFrames, e.Frames, 1000.0 * e.Frames / e.SampleRate) : "")
            + (e.Count > 0 ? string.Format(Strings.Diag_EntryLast, e.ElapsedText, e.LastFrameDescription) : "")
            + (e.Count > 0 && e.Capacity >= 0 ? string.Format(Strings.Diag_EntryRemaining, e.Available, e.Capacity) : "")
            + (e.MaxProcessingMilliseconds > 0 ? string.Format(Strings.Diag_EntryMaxProcessing, e.MaxProcessingMilliseconds) : "")
            + (e.Kind == AudioDiagnosticKind.NotificationTimeout ? string.Format(Strings.Diag_EntryGap, e.NotificationGapMilliseconds) : "")
            + (e.Kind == AudioDiagnosticKind.MidiLate && e.MaxFrames > 0 ? string.Format(Strings.Diag_EntryMidiMax, 1000.0 * e.MaxFrames / e.SampleRate) : ""))));
}

public interface IAudioDiagnosticsAwareNode
{
    void SetAudioDiagnostics(AudioDiagnostics diagnostics, string name);
}
