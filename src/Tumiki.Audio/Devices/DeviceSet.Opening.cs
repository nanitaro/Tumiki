// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using Tumiki.Audio.Engine;
using Tumiki.Core.Devices;
using Tumiki.Audio.Resources;

namespace Tumiki.Audio.Devices;

public sealed partial class DeviceSet
{
    void OpenAll(AudioSettings settings, AudioDeviceRef master, DeviceRequirements req,
        Func<AudioDeviceRef, DeviceOpenContext, Action<int>?, OpenAudioDevice> openOutput)
    {
        var context = OpenMaster(settings, master, req, openOutput);
        OpenAdditionalAudio(req, context, openOutput);
        OpenMidiDevices(req);
        ApplyMidiInputTiming(req.LowLatencyMidiInputs);
        PrepareBlockDevices(settings);
    }

    DeviceOpenContext OpenMaster(AudioSettings settings, AudioDeviceRef master, DeviceRequirements req,
        Func<AudioDeviceRef, DeviceOpenContext, Action<int>?, OpenAudioDevice> openOutput)
    {
        SampleRate = settings.SampleRate;
        BlockSize = settings.BlockSize;
        var ctx = new DeviceOpenContext(settings.SampleRate, settings.BlockSize, settings.LatencyMilliseconds, settings.BitDepth, settings.Dither,
            settings.MuteDitherOnSilence);
        bool IsAsioInput(AudioDeviceRef r) => req.AudioInputs.Any(i => i.Api == AudioApi.Asio && i.Id == r.Id);

        // マスターを先に開く。ASIO ならドライバのバッファの長さをブロックの長さにする。
        if (master.Api == AudioApi.Asio)
        {
            var asio = new AsioOpenDevice(master, ctx, IsAsioInput(master), needOutput: true);
            BlockSize = asio.FramesPerBuffer;
            if (asio.SampleRate != SampleRate) SampleRate = asio.SampleRate;
            asio.ConfigureOutput(EnsureMasterAvailable, 0);
            _master = asio;
        }
        else
        {
            _master = openOutput(master, ctx, EnsureMasterAvailable);
        }
        _audio[Key(master)] = _master;
        if (master.Api == AudioApi.WasapiExclusive && _master.OutputSampleRate is { } actualSampleRate)
        {
            SampleRate = actualSampleRate;
            if (SampleRate != settings.SampleRate)
                Warning = string.Format(Strings.Devices_RateChanged, settings.SampleRate, SampleRate);
        }
        ctx = ctx with { SampleRate = SampleRate, BlockSize = BlockSize };
        RecordingMaster = new(_master.OutputSampleRate ?? SampleRate, _master.OutputBitDepth ??
            (settings.BitDepth == AudioBitDepth.Auto ? AudioBitDepth.Float32 : settings.BitDepth), settings.Dither,
            settings.MuteDitherOnSilence);
        var queueFrames = (int)Math.Ceiling((_master.OutputBufferFrames ?? BlockSize) * (double)SampleRate / (_master.OutputSampleRate ?? SampleRate));
        // キュー容量に、ブロック切り上げ分と通知時刻のずれを吸収する2ブロック分を加える。
        _midiClock = new(SampleRate, queueFrames + BlockSize * 2);
        // デバイスは最初のバッファを埋め終えてから鳴り始めるので、そこで MIDI の時計の基準を置き直す
        if (_master.Output != null) _master.Output.DeviceReadCompleted = OnMasterReadCompleted;
        return ctx;
    }

    void OpenAdditionalAudio(DeviceRequirements req, DeviceOpenContext ctx,
        Func<AudioDeviceRef, DeviceOpenContext, Action<int>?, OpenAudioDevice> openOutput)
    {
        bool IsAsioInput(AudioDeviceRef r) => req.AudioInputs.Any(i => i.Api == AudioApi.Asio && i.Id == r.Id);
        foreach (var r in req.AudioOutputs)
        {
            if (_audio.ContainsKey(Key(r))) continue;
            TryOpen(r, () => r.Api == AudioApi.Asio
                ? OpenSecondaryAsio(r, ctx, IsAsioInput(r))
                : openOutput(r, ctx, null));
        }

        foreach (var r in req.AudioInputs)
        {
            if (_audio.TryGetValue(Key(r), out var existing) && existing.Input != null) continue;
            if (existing != null)
            {
                // ASIO の出力として開いているが、入力のチャンネルを開いていない (同じドライバは 2 回開けない)
                _openErrors.Add(new DeviceStatus(r.ToString(), Strings.Devices_AsioNoInput));
                continue;
            }
            TryOpen(r, () => r.Api switch
            {
                AudioApi.WinMM => new WaveInInputDevice(r, ctx),
                AudioApi.WasapiShared or AudioApi.WasapiExclusive or AudioApi.WasapiLoopback => new WasapiInputDevice(r, ctx),
                AudioApi.WasapiProcessLoopback => new ProcessLoopback.ProcessLoopbackInputDevice(r, ctx),
                AudioApi.Asio => new AsioOpenDevice(r, ctx, needInput: true, needOutput: false),
                _ => throw new NotSupportedException($"この API の入力には対応していません: {r.Api}"),
            });
        }
    }

    void OpenMidiDevices(DeviceRequirements req)
    {
        foreach (var r in req.MidiInputs)
        {
            try { _midiIn[(r.Api, r.Id)] = new MidiInputDevice(r); }
            catch (Exception ex) { _openErrors.Add(new DeviceStatus(r.ToString(), ex.Message)); }
        }
        foreach (var r in req.MidiOutputs)
        {
            try { _midiOut[(r.Api, r.Id)] = new MidiOutputDevice(r); }
            catch (Exception ex) { _openErrors.Add(new DeviceStatus(r.ToString(), ex.Message)); }
        }
    }

    void PrepareBlockDevices(AudioSettings settings)
    {
        _outputBuses = _audio.Values.Select(d => d.Output).OfType<OutputBus>().ToArray();
        _inputBuses = _audio.Values.Select(d => d.Input).OfType<InputBus>().ToArray();
        var masterMinimumMilliseconds = _master.Ref.Api switch { AudioApi.WinMM => 25, AudioApi.DirectSound => 10, _ => 0 };
        var masterPacketFrames = SampleRate * Math.Max(masterMinimumMilliseconds, settings.LatencyMilliseconds) / 1000;
        foreach (var device in _audio.Values)
        {
            if (device.Input is not { } input) continue;
            // ASIOマスターの全二重入出力は同じコールバック内で受け渡すので蓄積待ちは不要。
            if (device == _master && device.Ref.Api == AudioApi.Asio) continue;
            var inputPacketFrames = SampleRate * Math.Max(device.Ref.Api == AudioApi.WinMM ? 25 : 0, settings.LatencyMilliseconds) / 1000;
            if (device is AsioOpenDevice asio) inputPacketFrames = Math.Max(inputPacketFrames, asio.FramesPerBuffer);
            input.PrerollFrames = Math.Max(inputPacketFrames, masterPacketFrames) + BlockSize;
            input.MaxLatencyFrames = Math.Max(input.MaxLatencyFrames, input.PrerollFrames * 2);
        }
        _midiInputs = _midiIn.Values.ToArray();
        _midiOutputs = _midiOut.Values.ToArray();
    }
}
