// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using NAudio.Wave;
using Tumiki.Audio.Diagnostics;
using Tumiki.Core.Devices;
using Tumiki.Audio.Resources;

namespace Tumiki.Audio.Devices;

/// <summary>開いたオーディオデバイス。Output / Input のどちらか (ASIO は両方) を持つ。</summary>
internal abstract class OpenAudioDevice : IDisposable
{
    protected OpenAudioDevice(AudioDeviceRef deviceRef) => Ref = deviceRef;

    public AudioDeviceRef Ref { get; }

    public OutputBus? Output { get; protected set; }

    public InputBus? Input { get; protected set; }

    public virtual int? OutputSampleRate => null;

    /// <summary>再生キュー全体の容量 (出力形式のフレーム数)。MIDIの先読み予約に使う。</summary>
    public virtual int? OutputBufferFrames => null;

    public virtual string? OutputSampleFormat => null;
    public virtual AudioBitDepth? OutputBitDepth => null;

    public virtual string? OutputDither => null;

    public virtual DeviceAudioFormat? InputFormat => null;

    public virtual DeviceAudioFormat? OutputFormat => OutputSampleRate is { } rate && OutputSampleFormat is { } format
        ? new DeviceAudioFormat(rate, format) : null;

    /// <summary>動作中に起きたエラー (デバイスが止まったなど)。</summary>
    public string? Error { get; protected set; }

    /// <summary>画面に出す、状態の説明 (エラーではないもの。例: 対象を待っている)。なければ null。</summary>
    public virtual string? Info => null;

    protected AudioDiagnosticSource? DriverDiagnostics { get; private set; }

    public virtual void ConfigureDiagnostics(AudioDiagnostics diagnostics, int sampleRate)
    {
        DriverDiagnostics = diagnostics.Register(this, string.Format(Strings.Diag_SourceDevice, Ref.Name, Ref.Api), sampleRate);
        if (Input is { } input)
        {
            input.Ring.Diagnostics = diagnostics.Register(input.Ring, string.Format(Strings.Diag_SourceInput, Ref.Name, Ref.Api), sampleRate);
            // ループバックは無音中にパケットが届かないため、不足を音声異常として数えない。
            input.Ring.ReportUnderflow = Ref.Api is not (AudioApi.WasapiLoopback or AudioApi.WasapiProcessLoopback);
        }
        if (Output is { } output)
        {
            output.Ring.Diagnostics = diagnostics.Register(output.Ring, string.Format(Strings.Diag_SourceOutput, Ref.Name, Ref.Api), sampleRate);
            output.Ring.ReportUnderflow = true;
        }
    }

    public abstract void Start();

    public abstract void Dispose();

    protected void OnStopped(object? sender, StoppedEventArgs e)
    {
        if (e.Exception != null) Error = e.Exception.Message;
    }
}
