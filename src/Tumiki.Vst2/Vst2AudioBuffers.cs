// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Runtime.InteropServices;

namespace Tumiki.Vst2;

/// <summary>VST2 の音声領域と、プラグインへ渡すチャンネルごとのポインターを所有する。</summary>
internal sealed unsafe class Vst2AudioBuffers : IDisposable
{
    float* _audio;
    public float** Inputs { get; private set; }
    public float** Outputs { get; private set; }
    public int BlockSize { get; private set; }

    public void Allocate(int inputCount, int outputCount, int blockSize)
    {
        Dispose();
        BlockSize = blockSize;
        int ins = Math.Max(inputCount, 0), outs = Math.Max(outputCount, 0);
        _audio = (float*)NativeMemory.AllocZeroed((nuint)(sizeof(float) * BlockSize * (ins + outs)));
        Inputs = (float**)NativeMemory.AllocZeroed((nuint)(sizeof(nint) * Math.Max(ins, 1)));
        Outputs = (float**)NativeMemory.AllocZeroed((nuint)(sizeof(nint) * Math.Max(outs, 1)));
        for (int i = 0; i < ins; i++) Inputs[i] = _audio + BlockSize * i;
        for (int i = 0; i < outs; i++) Outputs[i] = _audio + BlockSize * (ins + i);
    }

    public Span<float> Input(int channel) => new(Inputs[channel], BlockSize);
    public Span<float> Output(int channel) => new(Outputs[channel], BlockSize);

    public void Dispose()
    {
        NativeMemory.Free(_audio); _audio = null;
        NativeMemory.Free(Inputs); Inputs = null;
        NativeMemory.Free(Outputs); Outputs = null;
    }
}
