// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

namespace Tumiki.Audio.Devices;

/// <summary>
/// 出力デバイス 1 つ分の受け渡し口。ブロックの間に出力ノードが Block へ足し込み、
/// ブロックの終わりに Commit でリングバッファへ送る。デバイスのコールバックはリングバッファから読む。
/// </summary>
public sealed class OutputBus
{
    readonly float[] _interleaved;

    public OutputBus(int channels, int blockSize, int ringFrames)
    {
        Channels = channels;
        Block = Enumerable.Range(0, channels).Select(_ => new float[blockSize]).ToArray();
        _interleaved = new float[channels * blockSize];
        Ring = new AudioRingBuffer(channels, ringFrames);
    }

    public int Channels { get; }

    /// <summary>チャンネルごとに分かれた、今のブロックの出力。</summary>
    public float[][] Block { get; }

    public AudioRingBuffer Ring { get; }

    /// <summary>
    /// デバイスのコールバックが、1 回分の読み込み (デバイスへ渡すバッファ) を終えたときに呼ぶ (コールバックのスレッド)。
    /// マスターだけに付ける (MIDI の時計の基準を、デバイスが鳴り始める時刻に合わせるため)。
    /// </summary>
    public Action? DeviceReadCompleted { get; set; }

    public void BeginBlock(int frames)
    {
        foreach (var ch in Block) ch.AsSpan(0, frames).Clear();
    }

    /// <summary>今のブロックの出力に、ゲインを掛ける (ブロックの中で、from から to へ直線で変える)。デバイスへ渡す前に、1 回だけ呼ぶ。</summary>
    public void ApplyGain(float from, float to, int frames)
    {
        var step = (to - from) / frames;
        foreach (var channel in Block)
        {
            for (int f = 0; f < frames; f++) channel[f] *= from + step * (f + 1);
        }
    }

    public void Commit(int frames)
    {
        for (int c = 0; c < Channels; c++)
        {
            var src = Block[c];
            for (int f = 0; f < frames; f++) _interleaved[f * Channels + c] = src[f];
        }
        Ring.Write(_interleaved.AsSpan(0, frames * Channels));
    }
}

/// <summary>
/// 入力デバイス 1 つ分の受け渡し口。デバイスのコールバックがリングバッファへ書き、
/// ブロックの始めに Pull で Block へ取り出す。入力ノードは Block を読む。
/// </summary>
public sealed class InputBus
{
    readonly float[] _interleaved;
    bool _primed;

    public InputBus(int channels, int blockSize, int ringFrames)
    {
        Channels = channels;
        Block = Enumerable.Range(0, channels).Select(_ => new float[blockSize]).ToArray();
        _interleaved = new float[channels * blockSize];
        Ring = new AudioRingBuffer(channels, ringFrames);
    }

    public int Channels { get; }

    public float[][] Block { get; }

    public AudioRingBuffer Ring { get; }

    /// <summary>
    /// 遅延がこれ以上たまったら古いデータを捨てる (フレーム数)。
    /// デバイス間のクロックのずれ (ドリフト) を、捨てるか 0 で埋めることで吸収する簡易な方法。
    /// </summary>
    public int MaxLatencyFrames { get; set; }

    /// <summary>初回・不足後に蓄積を待つ量。独立した入力・出力の通知周期とブロック端数を吸収する。</summary>
    public int PrerollFrames { get; set; }

    /// <summary>リングバッファから 1 ブロック分を取り出す。足りなければ 0 で埋める。足りなかったら false。</summary>
    public bool Pull(int frames)
    {
        if (PrerollFrames > 0 && !_primed)
        {
            if (Ring.AvailableFrames < Math.Max(frames, PrerollFrames))
            {
                // 初期充填・再充填の待機は意図した無音で、読み取り不足として重複集計しない。
                foreach (var channel in Block) channel.AsSpan(0, frames).Clear();
                return false;
            }
            _primed = true;
        }
        if (MaxLatencyFrames > 0) Ring.TrimTo(MaxLatencyFrames);
        var read = Ring.Read(_interleaved.AsSpan(0, frames * Channels));
        if (read < frames) _primed = false;
        for (int c = 0; c < Channels; c++)
        {
            var dst = Block[c];
            for (int f = 0; f < frames; f++) dst[f] = _interleaved[f * Channels + c];
        }
        return read == frames;
    }
}
