// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using NAudio.Wave;
using Tumiki.Audio.Devices;
using Tumiki.Core.Devices;

namespace Tumiki.Tests;

public sealed class PlayerOutputFormatsTests
{
    static DeviceOpenContext Context(AudioBitDepth depth = AudioBitDepth.Auto) => new(48000, 256, 20, depth);

    [Fact]
    public void 自動の候補は_floatと16bitの順で_明示した深度は変えない()
    {
        var candidates = PlayerOutputFormats.Candidates(Context(), 2, false, null, false).ToArray();
        Assert.Equal(2, candidates.Length);
        Assert.Equal(WaveFormatEncoding.IeeeFloat, candidates[0].Encoding);
        Assert.Equal(16, candidates[1].BitsPerSample);
        var explicitFormat = Assert.Single(PlayerOutputFormats.Candidates(Context(AudioBitDepth.Pcm24), 2, false, null, false));
        Assert.Equal(24, explicitFormat.BitsPerSample);
        Assert.Equal(48000, explicitFormat.SampleRate);
    }

    [Fact]
    public void 排他で要求形式に対応していれば_別の形式を探さない()
    {
        var requested = WaveFormat.CreateIeeeFloatWaveFormat(48000, 2);
        var selected = PlayerOutputFormats.ResolveExclusive(requested, Context(), requested, true, _ => true,
            _ => throw new InvalidOperationException("候補を探す必要はない"));
        Assert.Same(requested, selected);
    }

    [Fact]
    public void 明示した深度が非対応なら_代替形式に切り替えず失敗する()
    {
        var requested = new WaveFormat(48000, 24, 2);
        Assert.Throws<NotSupportedException>(() => PlayerOutputFormats.ResolveExclusive(requested, Context(AudioBitDepth.Pcm24), requested,
            true, _ => false, _ => throw new InvalidOperationException("深度を変えてはいけない")));
    }

    [Fact]
    public void 自動では_デバイスが返す対応形式を_追加の候補探索より優先する()
    {
        var requested = WaveFormat.CreateIeeeFloatWaveFormat(48000, 2);
        var closest = new WaveFormat(44100, 16, 2);
        var probes = 0;
        var selected = PlayerOutputFormats.ResolveExclusive(requested, Context(), closest, true, _ => { probes++; return false; }, _ => closest);
        Assert.Same(closest, selected);
        Assert.Equal(1, probes);
    }

    [Fact]
    public void 自動の探索は_追加出力のレートを保ち_マスターだけは別のレートも試す()
    {
        var requested = WaveFormat.CreateIeeeFloatWaveFormat(48000, 2);
        var mix = new WaveFormat(44100, 16, 2);
        Assert.Throws<NotSupportedException>(() => PlayerOutputFormats.ResolveExclusive(requested, Context(), mix, false,
            format => format.SampleRate == 44100, _ => null));
        var selected = PlayerOutputFormats.ResolveExclusive(requested, Context(), mix, true, format => format.SampleRate == 44100, _ => null);
        Assert.Equal(44100, selected.SampleRate);
        PlayerOutputFormats.ValidateSampleRate(selected, Context(), true);
        Assert.Throws<NotSupportedException>(() => PlayerOutputFormats.ValidateSampleRate(selected, Context(), false));
    }
}
