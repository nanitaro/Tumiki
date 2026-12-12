// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Text.Json;
using System.Text.Json.Nodes;
using Tumiki.Plugins.Resources;

namespace Tumiki.Plugins.Control;

/// <summary>パラメータの一覧に出す情報。Key は保存に使う識別子 (VST3 はパラメータ ID、VST2 は番号)。</summary>
public sealed record PluginParameterInfo(string Key, string Name);

/// <summary>MIDI の CC をパラメータに割り当てたもの。Channel = 0 はどのチャンネルでも。</summary>
public sealed record MidiLearnBinding(int Channel, int Controller, string ParameterKey, string ParameterName)
{
    public string Label => $"{(Channel == 0 ? Strings.Plugin_AllChannels : $"ch{Channel}")} CC{Controller} → {ParameterName}";
}

/// <summary>
/// MIDI ラーンの割り当て表。オーディオスレッドからは [チャンネル, CC] で引くだけにして、メモリを確保しない。
/// 割り当ての変更は画面スレッドで表を作り直し、まとめて差し替える。
/// </summary>
public sealed class MidiLearnMap
{
    /// <summary>[チャンネル 0〜15][CC 0〜127] → パラメータのハンドル (ノードが決める番号)。-1 は割り当てなし。</summary>
    int[][] _table = CreateTable();
    string? _learningKey;
    int _learnedChannel = -1;
    int _learnedController = -1;

    static int[][] CreateTable() => Enumerable.Range(0, 16).Select(_ => Enumerable.Repeat(-1, 128).ToArray()).ToArray();

    public IReadOnlyList<MidiLearnBinding> Bindings { get; private set; } = [];

    /// <summary>割り当てを設定し直す。resolve はパラメータの Key をノードのハンドルに変える (見つからなければ -1)。</summary>
    public void SetBindings(IReadOnlyList<MidiLearnBinding> bindings, Func<string, int> resolve)
    {
        var table = CreateTable();
        foreach (var b in bindings)
        {
            var handle = resolve(b.ParameterKey);
            if (handle < 0 || b.Controller is < 0 or > 127) continue;
            for (int ch = 0; ch < 16; ch++)
                if (b.Channel == 0 || b.Channel == ch + 1) table[ch][b.Controller] = handle;
        }
        Bindings = bindings;
        Volatile.Write(ref _table, table);
    }

    /// <summary>CC に割り当てられたパラメータのハンドル。なければ -1 (オーディオスレッド)。</summary>
    public int Lookup(int channel, int controller) => Volatile.Read(ref _table)[channel][controller & 0x7F];

    /// <summary>次に届いた CC を、このパラメータに割り当てる準備をする (画面スレッド)。</summary>
    public void BeginLearn(string parameterKey)
    {
        Volatile.Write(ref _learnedChannel, -1);
        Volatile.Write(ref _learnedController, -1);
        Volatile.Write(ref _learningKey, parameterKey);
    }

    public void CancelLearn() => Volatile.Write(ref _learningKey, null);

    public bool IsLearning => Volatile.Read(ref _learningKey) != null;

    /// <summary>ラーン中なら、届いた CC を記録して true を返す (オーディオスレッド)。</summary>
    public bool Capture(int channel, int controller)
    {
        if (Volatile.Read(ref _learningKey) == null) return false;
        Volatile.Write(ref _learnedController, controller);
        Volatile.Write(ref _learnedChannel, channel);
        Volatile.Write(ref _learningKey, null);
        return true;
    }

    /// <summary>ラーンで覚えた CC を取り出す (画面スレッド)。覚えていなければ false。</summary>
    public bool TryTakeLearned(out int channel, out int controller)
    {
        channel = Volatile.Read(ref _learnedChannel);
        controller = Volatile.Read(ref _learnedController);
        if (channel < 0 || controller < 0) return false;
        Volatile.Write(ref _learnedChannel, -1);
        Volatile.Write(ref _learnedController, -1);
        return true;
    }

    static readonly JsonSerializerOptions s_options = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    public static List<MidiLearnBinding> Read(JsonObject settings)
    {
        try { return settings["midiLearn"]?.Deserialize<List<MidiLearnBinding>>(s_options) ?? []; }
        catch (JsonException) { return []; }
    }

    public static void Write(JsonObject settings, IReadOnlyList<MidiLearnBinding> bindings) =>
        settings["midiLearn"] = JsonSerializer.SerializeToNode(bindings, s_options);
}
