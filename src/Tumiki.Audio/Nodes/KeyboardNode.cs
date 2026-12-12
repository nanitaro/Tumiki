// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Text.Json.Nodes;
using Tumiki.Audio.Engine;
using Tumiki.Core.Graph;

namespace Tumiki.Audio.Nodes;

/// <summary>
/// 画面の鍵盤。設定欄の鍵盤 (マウスや PC のキーボード) で弾いた音を、MIDI として出す (外部の機器がなくても音源を確かめられる)。
/// 画面スレッドが <see cref="Send"/> でリングに入れ、オーディオスレッドが次のブロックの先頭で出す (メモリは確保しない)。
/// チャンネル・ベロシティ・オクターブの設定は画面だけで使うので、変えてもノードは作り直さない。
/// </summary>
public sealed class KeyboardNode : IPanicAwareNode
{
    public const string TypeId = "util.keyboard";

    /// <summary>ためておけるメッセージの数。1 ブロックの間に、人の手でこれ以上は弾けない。</summary>
    const int Capacity = 256;

    readonly int[] _ring = new int[Capacity];
    long _write;
    long _read;

    public KeyboardNode(JsonObject settings)
    {
        Channel = Math.Clamp(NodeSettings.GetInt(settings, "channel", 1), 1, 16);
        Ports = [PortInfo.MidiOut("midi", "MIDI")];
    }

    public IReadOnlyList<PortInfo> Ports { get; }

    /// <summary>パニックで音を止めるチャンネル (1〜16)。設定欄が、チャンネルを変えたときに合わせる。</summary>
    public int Channel { get; set; }

    public bool TryApplySettings(JsonObject settings)
    {
        Channel = Math.Clamp(NodeSettings.GetInt(settings, "channel", 1), 1, 16);
        return true;
    }

    /// <summary>エンジンを動かす前に呼ばれる (オーディオスレッドは止まっている)。止まっている間に弾いた分は、開始と同時に鳴らないよう捨てる。</summary>
    public void Prepare(EngineFormat format) => Volatile.Write(ref _read, Volatile.Read(ref _write));

    /// <summary>MIDI のメッセージを 1 つ送る (画面スレッドからだけ呼ぶ)。いっぱいなら捨てて false。</summary>
    public bool Send(byte status, byte data1, byte data2)
    {
        var write = _write;
        if (write - Volatile.Read(ref _read) >= Capacity) return false;
        _ring[write % Capacity] = status | (data1 << 8) | (data2 << 16);
        Volatile.Write(ref _write, write + 1);
        return true;
    }

    public void Process(ProcessContext context)
    {
        var output = context.MidiOutputs[0];
        var write = Volatile.Read(ref _write);
        var read = _read;
        for (; read < write; read++) output.Add(MidiMessage.FromRaw(0, _ring[read % Capacity]));
        Volatile.Write(ref _read, read);
    }

    /// <summary>パニック: 弾いているチャンネルの音を止める (後ろの音源へ、オールノートオフとオールサウンドオフを送る)。</summary>
    public void Panic()
    {
        var status = (byte)(0xB0 | (Channel - 1));
        Send(status, 123, 0);
        Send(status, 120, 0);
    }

    public void Dispose() { }
}
