// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using Tumiki.Plugins.Control;

namespace Tumiki.Plugins;

/// <summary>
/// プラグインの画面 (エディタ) で、つまみなどが動かされたかを、パラメータの値の比べ合いで見つける (画面に依存しないので、テストできる)。
/// 使い方: エディタが開いているノードだけ、定期的に <see cref="Check"/> を呼ぶ。変わっていれば true (呼ぶ側が「変更あり」にする)。
/// 理由: VST3 の PerformEdit や VST2 の audioMasterAutomate、ブリッジの通知を足すより、変更が小さく、本体の中・ブリッジの
/// どちらでも同じ書き方 (パラメータの読み出し) で動く。限界: パラメータの値に出ない内部状態だけの変更は、見つけられない。
/// </summary>
public sealed class PluginChangeWatcher
{
    readonly Dictionary<Guid, long> _last = [];

    /// <summary>
    /// 値の並びが、前回から変わったか。最初の呼び出し (基準がないとき) は、基準にするだけで false。
    /// 値は 1e-6 より細かい違いを無視する (プラグインが返す値の、丸めのゆらぎで、変更とみなさないため)。
    /// </summary>
    public bool Check(Guid id, IReadOnlyList<ParameterValue> values)
    {
        var now = Fingerprint(values);
        if (!_last.TryGetValue(id, out var before))
        {
            _last[id] = now;
            return false;
        }
        _last[id] = now;
        return now != before;
    }

    /// <summary>基準を捨てる (ノードが作り直されたとき、エディタを閉じたとき)。</summary>
    public void Forget(Guid id) => _last.Remove(id);

    /// <summary>open に入っていないノードの基準を捨てる (エディタを閉じて、開き直したときに、基準を取り直すため)。</summary>
    public void Prune(IReadOnlyCollection<Guid> open)
    {
        foreach (var id in _last.Keys.Where(id => !open.Contains(id)).ToList()) _last.Remove(id);
    }

    internal static long Fingerprint(IReadOnlyList<ParameterValue> values)
    {
        // FNV-1a。キーと、丸めた値を混ぜる
        unchecked
        {
            var hash = 1469598103934665603L;
            foreach (var v in values)
            {
                foreach (var c in v.Key) hash = (hash ^ c) * 1099511628211L;
                hash = (hash ^ (long)Math.Round(v.Value * 1_000_000)) * 1099511628211L;
            }
            return hash;
        }
    }
}
