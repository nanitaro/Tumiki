// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Runtime.InteropServices;
using NAudio;
using NAudio.Wave;
using Tumiki.Core.Devices;

namespace Tumiki.Audio.Devices;

internal static class NativeOutputFormatProbe
{
    public static AudioOutputCapabilities QueryWinMM(AudioDeviceRef device, IEnumerable<int> sampleRates)
    {
        var index = Enumerable.Range(0, WaveOut.DeviceCount).FirstOrDefault(candidate =>
        {
            var name = WaveOut.GetCapabilities(candidate).ProductName;
            return name == device.Id || name == device.Name;
        }, -1);
        if (index < 0) throw new InvalidOperationException($"WinMM の出力デバイスが見つかりません: {device.Name}");
        var channels = Math.Max(1, WaveOut.GetCapabilities(index).Channels);
        return AudioOutputCapabilities.Probe(sampleRates, 48000, (rate, depth) =>
        {
            var formatPointer = WaveFormat.MarshalToPtr(AudioSampleFormats.Create(rate, channels, depth));
            try
            {
                var result = WaveOutOpen(out _, new IntPtr(index), formatPointer, IntPtr.Zero, IntPtr.Zero, 1);
                if (result == MmResult.WaveBadFormat) return false;
                MmException.Try(result, "waveOutOpen (query)");
                return true;
            }
            finally
            {
                Marshal.FreeHGlobal(formatPointer);
            }
        });
    }

    public static unsafe AudioOutputCapabilities QueryDirectSound(AudioDeviceRef device, IEnumerable<int> sampleRates)
    {
        var deviceGuid = Guid.Parse(device.Id);
        Marshal.ThrowExceptionForHR(DirectSoundCreate(in deviceGuid, out var directSound, IntPtr.Zero));
        try
        {
            var vtable = *(IntPtr**)directSound;
            var setCooperativeLevel = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, int>)vtable[6];
            Marshal.ThrowExceptionForHR(setCooperativeLevel(directSound, GetDesktopWindow(), 2));
            return AudioOutputCapabilities.Probe(sampleRates, 48000, (rate, depth) =>
            {
                var format = AudioSampleFormats.Create(rate, 2, depth);
                var formatPointer = WaveFormat.MarshalToPtr(format);
                try
                {
                    var description = new DirectSoundBufferDescription
                    {
                        Size = Marshal.SizeOf<DirectSoundBufferDescription>(),
                        Flags = 0x1C180,
                        BufferBytes = (uint)(Math.Max(1, rate / 25) * format.BlockAlign),
                        Format = formatPointer,
                    };
                    var createBuffer = (delegate* unmanaged[Stdcall]<IntPtr, DirectSoundBufferDescription*, IntPtr*, IntPtr, int>)(*(IntPtr**)directSound)[3];
                    IntPtr buffer = IntPtr.Zero;
                    var result = createBuffer(directSound, &description, &buffer, IntPtr.Zero);
                    if (buffer != IntPtr.Zero) Marshal.Release(buffer);
                    if (result == unchecked((int)0x88780064)) return false;
                    Marshal.ThrowExceptionForHR(result);
                    return true;
                }
                finally
                {
                    Marshal.FreeHGlobal(formatPointer);
                }
            });
        }
        finally
        {
            Marshal.Release(directSound);
        }
    }

    [StructLayout(LayoutKind.Sequential, Pack = 2)]
    struct DirectSoundBufferDescription
    {
        public int Size;
        public uint Flags;
        public uint BufferBytes;
        public int Reserved;
        public IntPtr Format;
        public Guid Algorithm;
    }

    [DllImport("winmm.dll", EntryPoint = "waveOutOpen", ExactSpelling = true)]
    static extern MmResult WaveOutOpen(out IntPtr handle, IntPtr deviceId, IntPtr format, IntPtr callback, IntPtr instance, uint flags);

    [DllImport("dsound.dll", ExactSpelling = true)]
    static extern int DirectSoundCreate(in Guid device, out IntPtr directSound, IntPtr outer);

    [DllImport("user32.dll", ExactSpelling = true)]
    static extern IntPtr GetDesktopWindow();
}
