// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Text.RegularExpressions;
using NAudio.Vst3;

namespace Tumiki.Plugins;

/// <summary>プラグインのメタデータから、MIDI チャンネルと音色パラメータの対応を決める。</summary>
internal static partial class Vst3ProgramMapping
{
    /// <summary>
    /// 単一パラメータ、プラグインの明示的な対応、名前・宣言順の推測の順に選び、最後に利用者の設定で上書きする。
    /// 明示的な対応が一部だけでもある場合、残りのチャンネルは推測で補わない。
    /// </summary>
    public static (Vst3Parameter?[] Parameters, IReadOnlyList<string>?[] Names) Build(
        Vst3ParameterCollection allParameters, IReadOnlyList<Vst3Unit> units, IReadOnlyList<Vst3ProgramList> lists,
        Func<int, Vst3Parameter?> forChannel, IReadOnlyDictionary<int, uint> overrides)
    {
        var parameters = new Vst3Parameter?[16];
        var names = new IReadOnlyList<string>?[16];
        var candidates = allParameters.Where(p => p.IsProgramChange).ToList();
        if (candidates.Count == 1)
            Array.Fill(parameters, candidates[0]);
        else if (candidates.Count > 1)
        {
            for (int ch = 0; ch < 16; ch++) parameters[ch] = forChannel(ch);
            if (parameters.All(p => p == null)) GuessProgramParameters(units, candidates, parameters);
        }

        foreach (var (channel, id) in overrides)
            if (channel is >= 1 and <= 16 && allParameters.TryGetById(id, out var p) && p != null) parameters[channel - 1] = p;

        for (int i = 0; i < 16; i++) names[i] = parameters[i] is { } p ? ProgramListFor(units, lists, p)?.Programs : null;
        return (parameters, names);
    }

    [GeneratedRegex(@"\bch(?:annel)?\s*0*(\d{1,2})\b", RegexOptions.IgnoreCase)]
    private static partial Regex ChannelNumber();

    /// <summary>プラグインがチャンネルとユニットの対応を答えないときの推測: 名前の "Ch 1" などの番号、なければ宣言順。</summary>
    static void GuessProgramParameters(IReadOnlyList<Vst3Unit> units, List<Vst3Parameter> candidates, Vst3Parameter?[] parameters)
    {
        foreach (var p in candidates)
        {
            var unitName = units.FirstOrDefault(u => u.Id == p.UnitId)?.Name ?? "";
            var match = ChannelNumber().Match(p.Title);
            if (!match.Success) match = ChannelNumber().Match(unitName);
            if (match.Success && int.TryParse(match.Groups[1].Value, out var ch) && ch is >= 1 and <= 16 && parameters[ch - 1] == null)
                parameters[ch - 1] = p;
        }
        if (parameters.All(p => p == null))
            for (int i = 0; i < Math.Min(16, candidates.Count); i++) parameters[i] = candidates[i];
    }

    /// <summary>プログラム用パラメータが選ぶプログラムリスト (パラメータのユニットのリスト、ID が同じリスト、1 つしかなければそれ)。</summary>
    static Vst3ProgramList? ProgramListFor(IReadOnlyList<Vst3Unit> units, IReadOnlyList<Vst3ProgramList> lists, Vst3Parameter parameter)
    {
        var unit = units.FirstOrDefault(u => u.Id == parameter.UnitId);
        return lists.FirstOrDefault(l => unit != null && l.Id == unit.ProgramListId)
            ?? lists.FirstOrDefault(l => l.Id == parameter.Id)
            ?? (lists.Count == 1 ? lists[0] : null);
    }
}
