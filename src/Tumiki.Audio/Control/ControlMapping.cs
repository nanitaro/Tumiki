// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using Tumiki.Core.Project;

namespace Tumiki.Audio.Control;

/// <summary>OSC のメッセージを、操作に直す (アドレスは決め打ち)。画面にも、セッションにも依存しないので、テストできる。</summary>
public static class OscMapping
{
    /// <summary>
    /// メッセージを操作にする。知らないアドレスや、引数が足りないものは null。
    /// ボタン (再生・停止・パニック・パッチ・次 / 前のパッチ) は、引数が 0 以下のとき (離したとき) は無視する (TouchOSC などは、押すと 1、離すと 0 を送るため)。
    /// </summary>
    public static ControlCommand? Translate(OscMessage message)
    {
        var parts = message.Address.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0) return null;
        // NaN や ±∞ は、引数なし (= 押した・切り替え) と取り違えないよう、メッセージごと捨てる
        if (message.IsNonFinite(0)) return null;
        var pressed = message.Number(0) is not { } first || first > 0; // 引数なしも、押したとして扱う

        switch (parts)
        {
            case ["transport", "play"]: return pressed ? new ControlCommand(ControlKind.TransportPlay) : null;
            case ["transport", "stop"]: return pressed ? new ControlCommand(ControlKind.TransportStop) : null;
            case ["transport", "toggle"]: return pressed ? new ControlCommand(ControlKind.TransportToggle) : null;
            case ["panic"]: return pressed ? new ControlCommand(ControlKind.Panic) : null;
            case ["tempo"]:
                return message.Number(0) is { } bpm ? new ControlCommand(ControlKind.Tempo, Value: bpm) : null;
            case ["patch", "next"]: return pressed ? new ControlCommand(ControlKind.PatchNext) : null;
            case ["patch", "prev"] or ["patch", "previous"]: return pressed ? new ControlCommand(ControlKind.PatchPrevious) : null;
            case ["patch"]:
                return message.Number(0) is { } index && index >= 0 ? new ControlCommand(ControlKind.Patch, Value: Math.Floor(index)) : null;
            case ["node", var name, "mute"]:
                return new ControlCommand(ControlKind.Mute, NodeName: name, Value: SwitchValue(message));
            case ["node", var name, "bypass"]:
                return new ControlCommand(ControlKind.Bypass, NodeName: name, Value: SwitchValue(message));
            case ["node", var name, "gain"]:
                return message.Number(0) is { } db ? new ControlCommand(ControlKind.Gain, NodeName: name, Value: db) : null;
            default: return null;
        }
    }

    /// <summary>引数なし = 切り替え、あれば 0.5 以上で「入れる」、未満で「切る」 (true / false、int、float)。</summary>
    static double SwitchValue(OscMessage message) =>
        message.Number(0) is { } v ? (v >= 0.5 ? 1 : 0) : ControlCommand.Toggle;
}

/// <summary>MIDI の割り当て 1 行と、届いた MIDI から、操作を決める。</summary>
public static class MidiControlMapper
{
    /// <summary>
    /// 届いた MIDI (status と 2 つのデータ) が、割り当てに合っていれば、操作にする。デバイスが合うかは、呼ぶ側が見る。
    /// ノートは、ノートオン (ベロシティ 1 以上) を「押した (127)」、ノートオフ・ベロシティ 0 を「離した (0)」として、CC と同じ 0〜127 の値に直す。
    /// </summary>
    public static ControlCommand? Map(ControlBinding binding, byte status, byte data1, byte data2)
    {
        if (!TryReadValue(binding, status, data1, data2, out var value)) return null;
        var pressed = value >= 64;
        switch (binding.Kind)
        {
            case ControlKind.Mute:
            case ControlKind.Bypass:
                if (binding.Toggle) return pressed ? new ControlCommand(binding.Kind, NodeId: binding.NodeId, Value: ControlCommand.Toggle) : null;
                return new ControlCommand(binding.Kind, NodeId: binding.NodeId, Value: pressed ? 1 : 0);
            case ControlKind.Gain:
                return new ControlCommand(ControlKind.Gain, NodeId: binding.NodeId, Value: Scale(binding, value));
            case ControlKind.Tempo:
                return new ControlCommand(ControlKind.Tempo, Value: Scale(binding, value));
            case ControlKind.Patch:
                return pressed ? new ControlCommand(ControlKind.Patch, Value: binding.PatchIndex) : null;
            default: // 再生・停止・切り替え・パニック・次のパッチ・前のパッチ: 押したときだけ
                return pressed ? new ControlCommand(binding.Kind) : null;
        }
    }

    /// <summary>届いた MIDI が、割り当てのチャンネル・種類・番号に合うか。合えば、0〜127 の値を返す。</summary>
    static bool TryReadValue(ControlBinding binding, byte status, byte data1, byte data2, out int value)
    {
        value = 0;
        if (status >= 0xF0) return false;
        if (binding.Channel != 0 && (status & 0x0F) != binding.Channel - 1) return false;
        if (data1 != binding.Number) return false;
        var command = status & 0xF0;
        switch (binding.Source)
        {
            case ControlSource.Cc when command == 0xB0:
                value = data2;
                return true;
            case ControlSource.Note when command == 0x90:
                value = data2 > 0 ? 127 : 0;
                return true;
            case ControlSource.Note when command == 0x80:
                value = 0;
                return true;
            default:
                return false;
        }
    }

    static double Scale(ControlBinding binding, int value) => binding.Min + value / 127.0 * (binding.Max - binding.Min);
}
