// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using Tumiki.Audio.Engine;

namespace Tumiki.Plugins.Control;

/// <summary>ルーターがプログラムの番号を決めるために、プラグインに問い合わせること。</summary>
public interface IProgramTarget
{
    /// <summary>"VST3"、"VST2"、"CLAP"、"DX"、"LV2" のどれか。</summary>
    string Format { get; }

    /// <summary>VST3: そのチャンネル (0〜15) を受け持つプログラム用パラメータがあるか。</summary>
    bool HasProgramParameter(int channel);

    /// <summary>そのチャンネルで選べるプログラムの数。わからなければ 0。</summary>
    int ProgramCount(int channel);
}

public enum ProgramAction
{
    /// <summary>プログラムチェンジでもバンクセレクトでもない。いつもどおりに扱う。</summary>
    NotHandled,
    /// <summary>プラグインへそのまま渡す。バンクセレクトの場合、渡した結果を ReportBankForwarded で知らせる。</summary>
    Forward,
    /// <summary>捨てる。</summary>
    Swallow,
    /// <summary>VST3: プログラム用パラメータを Index 番に動かす。</summary>
    SetParameter,
    /// <summary>VST2: effSetProgram で Index 番に切り替える (オーディオスレッドの外で)。</summary>
    SetProgram,
    /// <summary>ホスト側のプログラムマップの Entry を読み込む (オーディオスレッドの外で)。</summary>
    LoadMapEntry,
}

/// <summary>ルーターの判断。AllNotesOff が true なら、切り替えの前にそのチャンネルの音を止める。</summary>
public readonly record struct ProgramDecision(ProgramAction Action, int Channel, int Index, ProgramMapEntry? Entry, bool AllNotesOff)
{
    public static ProgramDecision NotHandled => new(ProgramAction.NotHandled, 0, 0, null, false);
}

/// <summary>画面に出す、チャンネルごとの状態。</summary>
public readonly record struct ChannelProgramStatus(
    int Channel, int Msb, int Lsb, int Program, bool BankHandledByPlugin, ProgramAction LastAction, int LastIndex, bool OutOfRange, long Changes);

/// <summary>
/// プログラムチェンジとバンクセレクトを、プラグインの形式と設定に合わせて振り分ける。
/// チャンネル 1〜16 それぞれについて、バンクセレクトの値と今のプログラムを覚えておく。
/// Handle はオーディオスレッドから呼ぶ (メモリを確保しない)。設定の差し替えと状態の読み出しは画面スレッドから。
/// </summary>
public sealed class ProgramChangeRouter
{
    sealed class ChannelState
    {
        public int Msb;
        public int Lsb;
        public int Program = -1;
        public bool BankHandledByPlugin;
        public ProgramAction LastAction;
        public int LastIndex = -1;
        public bool OutOfRange;
        public long Changes;
    }

    readonly ChannelState[] _channels = Enumerable.Range(0, 16).Select(_ => new ChannelState()).ToArray();
    ProgramChangeSettings _settings;

    public ProgramChangeRouter(ProgramChangeSettings? settings = null) => _settings = settings ?? new();

    public ProgramChangeSettings Settings
    {
        get => Volatile.Read(ref _settings);
        set => Volatile.Write(ref _settings, value);
    }

    /// <summary>メッセージを振り分ける (オーディオスレッド)。</summary>
    public ProgramDecision Handle(in MidiMessage m, IProgramTarget target)
    {
        if (!m.IsChannelMessage) return ProgramDecision.NotHandled;
        var channel = m.Channel;
        var state = _channels[channel];

        if (m.Command == 0xB0 && m.Data1 is 0 or 32)
        {
            if (m.Data1 == 0) state.Msb = m.Data2 & 0x7F;
            else state.Lsb = m.Data2 & 0x7F;
            return new ProgramDecision(ProgramAction.Forward, channel, 0, null, false);
        }
        if (m.Command != 0xC0) return ProgramDecision.NotHandled;

        var settings = Settings;
        var program = m.Data1 & 0x7F;
        state.Program = program;
        state.Changes++;
        state.OutOfRange = false;

        var entry = FindEntry(settings, channel + 1, state.Msb, state.Lsb, program);
        var vst3 = target.Format == "VST3";
        var decision = settings.Mode switch
        {
            ProgramChangeMode.Ignore => Swallow(channel),
            ProgramChangeMode.Map => entry != null ? Load(channel, entry, settings) : Swallow(channel),
            ProgramChangeMode.Passthrough => Forward(channel, settings),
            ProgramChangeMode.Parameter or ProgramChangeMode.SetProgram => Native(channel, program, state, settings, target, vst3),
            _ => entry != null ? Load(channel, entry, settings)
                : vst3 ? Native(channel, program, state, settings, target, vst3: true)
                : Forward(channel, settings),
        };
        state.LastAction = decision.Action;
        state.LastIndex = decision.Action is ProgramAction.SetParameter or ProgramAction.SetProgram ? decision.Index : program;
        return decision;
    }

    /// <summary>バンクセレクトを Forward した結果、プラグインが CC として受け付けたかを知らせる (オーディオスレッド)。</summary>
    public void ReportBankForwarded(int channel, bool handledByPlugin) => _channels[channel].BankHandledByPlugin = handledByPlugin;

    /// <summary>プラグインの仕組みでプログラムを選ぶ (VST3 はパラメータ、VST2 は effSetProgram)。</summary>
    ProgramDecision Native(int channel, int program, ChannelState state, ProgramChangeSettings settings, IProgramTarget target, bool vst3)
    {
        if (vst3 && !target.HasProgramParameter(channel)) return Swallow(channel);
        var count = target.ProgramCount(channel);
        var index = ProgramIndex(settings.BankMode, state.Msb, state.Lsb, program, count, state.BankHandledByPlugin);
        if (count > 0 && index >= count)
        {
            state.OutOfRange = true;
            return Swallow(channel);
        }
        return new ProgramDecision(vst3 ? ProgramAction.SetParameter : ProgramAction.SetProgram, channel, index, null, settings.AllNotesOff);
    }

    /// <summary>バンクとプログラムから、プログラムリストの中の番号を計算する。</summary>
    public static int ProgramIndex(BankMode mode, int msb, int lsb, int program, int programCount, bool bankHandledByPlugin) => mode switch
    {
        BankMode.None => program,
        BankMode.Msb => msb * 128 + program,
        BankMode.Lsb => lsb * 128 + program,
        BankMode.MsbLsb => (msb * 128 + lsb) * 128 + program,
        _ => !bankHandledByPlugin && programCount > 128 ? msb * 128 + program : program,
    };

    static ProgramMapEntry? FindEntry(ProgramChangeSettings settings, int channel, int msb, int lsb, int program)
    {
        // 条件のきつい行 (チャンネルやバンクを指定した行) を優先する
        ProgramMapEntry? best = null;
        var bestScore = -1;
        foreach (var e in settings.Map)
        {
            if (!e.Matches(channel, msb, lsb, program)) continue;
            var score = (e.Channel != 0 ? 4 : 0) + (e.Msb >= 0 ? 2 : 0) + (e.Lsb >= 0 ? 1 : 0);
            if (score > bestScore) (best, bestScore) = (e, score);
        }
        return best;
    }

    static ProgramDecision Swallow(int channel) => new(ProgramAction.Swallow, channel, 0, null, false);

    static ProgramDecision Forward(int channel, ProgramChangeSettings settings) => new(ProgramAction.Forward, channel, 0, null, settings.AllNotesOff);

    static ProgramDecision Load(int channel, ProgramMapEntry entry, ProgramChangeSettings settings) =>
        new(ProgramAction.LoadMapEntry, channel, entry.Program, entry, settings.AllNotesOff);

    /// <summary>チャンネルごとの状態 (画面スレッド)。</summary>
    public ChannelProgramStatus[] Snapshot() => _channels.Select((s, i) =>
        new ChannelProgramStatus(i + 1, s.Msb, s.Lsb, s.Program, s.BankHandledByPlugin, s.LastAction, s.LastIndex, s.OutOfRange, s.Changes)).ToArray();
}
