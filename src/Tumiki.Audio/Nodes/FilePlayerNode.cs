// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Text.Json.Nodes;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;
using Tumiki.Audio.Engine;
using Tumiki.Core.Graph;
using Tumiki.Audio.Resources;

namespace Tumiki.Audio.Nodes;

/// <summary>
/// オーディオファイルの再生。ファイルは、別のスレッドで丸ごと読み込み、エンジンのサンプルレートに直して、ステレオで持つ
/// (読み込みが終わるまでは無音)。トランスポートに合わせる設定では、トランスポートの再生中だけ、その位置の音を出す。
/// 合わせない設定では、エンジンが動いている間、先頭から流れ続ける。
/// </summary>
public sealed class FilePlayerNode : IAudioNode, ILargeMemoryNode
{
    public const string TypeId = "util.fileplayer";

    /// <summary>メモリに持つ長さの上限 (分)。</summary>
    public const int MaxMinutes = 20;

    readonly string _path;
    bool _loop;
    bool _followTransport;
    float _gain;
    float[]? _data; // ステレオを交互に並べたもの
    long _length; // フレーム数
    long _freePosition;
    int _loadedRate;
    readonly BackgroundFileLoader _loader = new();
    string _status = Strings.File_NoFileSelected;
    readonly string? _blockedReason;
    string _fileInfo = Strings.File_NoFileInfo;

    public FilePlayerNode(JsonObject settings)
    {
        _path = FileNodeSettings.GetPath(settings);
        _blockedReason = FileNodeSettings.BlockedReason(settings);
        if (_blockedReason is not null) _status = _blockedReason;
        Apply(settings);
        StartLoad(NodeFactoryContext.SampleRate);
    }

    public IReadOnlyList<PortInfo> Ports { get; } = [PortInfo.AudioOut("out1", "L"), PortInfo.AudioOut("out2", "R")];

    /// <summary>読み込みの状態の説明 (画面の表示用)。</summary>
    public string Status => Volatile.Read(ref _status);
    public string FileInfo => Volatile.Read(ref _fileInfo);

    void Apply(JsonObject settings)
    {
        Volatile.Write(ref _loop, FileNodeSettings.GetBool(settings, "loop", false));
        Volatile.Write(ref _followTransport, FileNodeSettings.GetBool(settings, "followTransport", true));
        Volatile.Write(ref _gain, GainNode.DbToGain(NodeSettings.GetDouble(settings, "gainDb", 0)));
    }

    public bool TryApplySettings(JsonObject settings)
    {
        // ファイルが変わったら、作り直して読み込む。読まない理由が変わったときも (空から URL に変えたなど。状態欄の文言を作り直すため)
        if (FileNodeSettings.GetPath(settings) != _path || FileNodeSettings.BlockedReason(settings) != _blockedReason) return false;
        Apply(settings);
        return true;
    }

    public void Prepare(EngineFormat format)
    {
        // トランスポートに合わせないときの位置は、エンジンを開始するたびに、先頭へ戻す (止めて開始し直すと、また先頭から流れる)。
        // Prepare が呼ばれるのは、エンジンが止まっているあいだか、作った直後だけなので、オーディオスレッドとはぶつからない
        _freePosition = 0;
        if (format.SampleRate != _loadedRate && _path.Length > 0) StartLoad(format.SampleRate);
    }

    sealed record LoadedAudio(float[] Samples, long Frames, string FileInfo, string Status);

    void StartLoad(int sampleRate)
    {
        _loadedRate = sampleRate;
        if (_path.Length == 0) return;
        _ = _loader.Start(
            () =>
            {
                Volatile.Write(ref _status, Strings.File_Loading);
                Volatile.Write(ref _fileInfo, Strings.File_LoadingInfo);
                Volatile.Write(ref _data, null);
            },
            cancellation => Read(sampleRate, cancellation),
            loaded =>
            {
                Volatile.Write(ref _length, loaded.Frames);
                Volatile.Write(ref _data, loaded.Samples);
                Volatile.Write(ref _fileInfo, loaded.FileInfo);
                Volatile.Write(ref _status, loaded.Status);
            },
            error =>
            {
                Volatile.Write(ref _fileInfo, Strings.File_NoInfo);
                Volatile.Write(ref _status, string.Format(Strings.File_CannotLoad, error.Message));
            });
    }

    LoadedAudio Read(int sampleRate, CancellationToken cancellation)
    {
        using var reader = new AudioFileInput(_path);
        ISampleProvider source = reader.Samples;
        if (source.WaveFormat.SampleRate != sampleRate) source = new WdlResamplingSampleProvider(source, sampleRate);
        var channels = source.WaveFormat.Channels;
        var maxFrames = (long)sampleRate * 60 * MaxMinutes;
        var chunks = new List<float[]>();
        long frames = 0;
        var buffer = new float[16384 * channels];
        int read;
        while ((read = source.Read(buffer)) > 0)
        {
            cancellation.ThrowIfCancellationRequested();
            var count = read / channels;
            frames += count;
            if (frames > maxFrames) throw new InvalidDataException(string.Format(Strings.File_TooLong, MaxMinutes));
            var stereo = new float[count * 2];
            for (int f = 0; f < count; f++)
            {
                stereo[f * 2] = buffer[f * channels];
                stereo[f * 2 + 1] = channels > 1 ? buffer[f * channels + 1] : buffer[f * channels];
            }
            chunks.Add(stereo);
        }

        var all = new float[frames * 2];
        long offset = 0;
        foreach (var chunk in chunks)
        {
            chunk.CopyTo(all, offset);
            offset += chunk.Length;
        }
        cancellation.ThrowIfCancellationRequested();
        return new LoadedAudio(all, frames, reader.Description, string.Format(Strings.File_Duration, frames / (double)sampleRate, reader.Samples.WaveFormat.Channels));
    }

    public void Process(ProcessContext context)
    {
        var data = Volatile.Read(ref _data);
        if (data == null || data.Length == 0) return;
        var length = Volatile.Read(ref _length);
        var transport = context.Transport;
        var follow = Volatile.Read(ref _followTransport);
        long position;
        if (follow)
        {
            if (!transport.IsPlaying) return;
            position = transport.PositionSamples;
        }
        else
        {
            position = _freePosition;
            _freePosition += context.Frames;
        }

        var loop = Volatile.Read(ref _loop);
        var gain = Volatile.Read(ref _gain);
        var left = context.Output(0);
        var right = context.Output(1);
        for (int f = 0; f < context.Frames; f++)
        {
            var p = position + f;
            if (loop) p %= length;
            else if (p >= length) break;
            left[f] = data[p * 2] * gain;
            right[f] = data[p * 2 + 1] * gain;
        }
    }

    public void Dispose()
    {
        _loader.Dispose();
        Volatile.Write(ref _data, null);
    }
}
