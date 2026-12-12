// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Text.Json.Nodes;
using Tumiki.Audio.Engine;
using Tumiki.Core.Graph;

namespace Tumiki.Audio.Nodes;

/// <summary>選択したチャンネルだけを、番号を変えずに通す。</summary>
public sealed class MidiChannelFilterNode : IAudioNode
{
    public const string TypeId = "util.midi.channelFilter";
    public const int AllChannels = 0xFFFF;
    const int SystemFlag = 1 << 16;

    // 選択とシステムメッセージの設定を、ブロック単位で一度に読み取る。
    int _settings;
    int _previousMask;
    int _pendingCleanup;
    readonly int[] _notes = new int[16 * 128];
    readonly bool[] _sustain = new bool[16];
    readonly bool[] _sostenuto = new bool[16];

    public MidiChannelFilterNode(JsonObject settings) => Apply(settings);

    public IReadOnlyList<PortInfo> Ports { get; } =
        [PortInfo.MidiIn("in", "MIDI"), PortInfo.MidiOut("out", "MIDI")];

    void Apply(JsonObject settings) => Volatile.Write(ref _settings,
        (NodeSettings.GetInt(settings, "channelMask", AllChannels) & AllChannels) |
        (NodeSettings.GetBool(settings, "passSystem", true) ? SystemFlag : 0));

    public bool TryApplySettings(JsonObject settings)
    {
        Apply(settings);
        return true;
    }

    public void Prepare(EngineFormat format)
    {
        Array.Clear(_notes);
        Array.Clear(_sustain);
        Array.Clear(_sostenuto);
        _previousMask = 0;
        _pendingCleanup = 0;
    }

    public void Process(ProcessContext context)
    {
        var settings = Volatile.Read(ref _settings);
        var mask = settings & AllChannels;
        _pendingCleanup |= _previousMask & ~mask;
        _previousMask = mask;
        var input = context.MidiInputs[0];
        var output = context.MidiOutputs[0];

        // 入力のないブロックでも消音する。容量不足なら未送信分を次のブロックで再試行する。
        for (int ch = 0; ch < 16; ch++)
            if ((_pendingCleanup & (1 << ch)) != 0 && Cleanup(output, ch))
                _pendingCleanup &= ~(1 << ch);

        input.SortByOffset();
        foreach (ref readonly var m in input.Messages)
        {
            if (!m.IsChannelMessage)
            {
                if ((settings & SystemFlag) != 0) output.AddFrom(input, m);
                continue;
            }
            if ((mask & ~_pendingCleanup & (1 << m.Channel)) == 0) continue;
            // 実際に出力に入ったメッセージだけを記録する。
            if (!output.Add(m)) continue;
            var ch = m.Channel;
            if (m.Data1 < 128 && MidiNote.IsOn(m)) _notes[MidiNote.Key(m)]++;
            else if (m.Data1 < 128 && MidiNote.IsOff(m))
            {
                var key = MidiNote.Key(m);
                if (_notes[key] > 0) _notes[key]--;
            }
            else if (m.Command == 0xB0)
            {
                switch (m.Data1)
                {
                    case 64: _sustain[ch] = m.Data2 >= 64; break;
                    case 66: _sostenuto[ch] = m.Data2 >= 64; break;
                    case 121:
                        _sustain[ch] = _sostenuto[ch] = false;
                        break;
                    case 120:
                    case 123:
                        Array.Clear(_notes, ch * 128, 128);
                        break;
                }
            }
        }
    }

    bool Cleanup(MidiBuffer output, int ch)
    {
        if (_sustain[ch])
        {
            if (!output.Add(new MidiMessage(0, (byte)(0xB0 | ch), 64, 0))) return false;
            _sustain[ch] = false;
        }
        if (_sostenuto[ch])
        {
            if (!output.Add(new MidiMessage(0, (byte)(0xB0 | ch), 66, 0))) return false;
            _sostenuto[ch] = false;
        }
        for (int note = 0; note < 128; note++)
        {
            var key = ch * 128 + note;
            while (_notes[key] > 0)
            {
                if (!output.Add(new MidiMessage(0, (byte)(0x80 | ch), (byte)note, 0))) return false;
                _notes[key]--;
            }
        }
        return true;
    }

    public void Dispose() { }
}
