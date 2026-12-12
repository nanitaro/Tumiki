// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Collections.Frozen;
using Tumiki.Core.Plugins;

namespace Tumiki.Plugins;

/// <summary>
/// VST3 のプラグインがエディタを持つかの表。VST3 には「エディタを持つ」という印がなく、ビューを作ってみないと分からないが、
/// 使用中のプロセスで作ってすぐ捨てると、落ちるプラグインがある (TDR Nova 2.2.0)。
/// そこで、スキャンのときに別プロセスで確かめた結果を、ここに入れて使う。
/// </summary>
public sealed class PluginEditorTable
{
    // 読み込みのスレッドからも読むので、作り直した表ごと差し替える
    FrozenDictionary<string, bool> _known = FrozenDictionary<string, bool>.Empty;

    /// <summary>スキャンの結果で入れ直す (起動時のキャッシュと、スキャンし直したあと)。有無が分からないものは入れない。</summary>
    public void SetKnown(IEnumerable<PluginInfo> plugins)
    {
        var table = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in plugins)
            if (p is { Format: "VST3", HasEditor: { } hasEditor }) table[Key(p.Path, p.ClassId)] = hasEditor;
        Volatile.Write(ref _known, table.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase));
    }

    /// <summary>VST3 のクラスがエディタを持つか。スキャンしていない・確かめられなかったものは null。</summary>
    public bool? Find(string path, string classId) =>
        Volatile.Read(ref _known).TryGetValue(Key(path, classId), out var hasEditor) ? hasEditor : null;

    static string Key(string path, string classId) => $"{path}|{classId}";
}
