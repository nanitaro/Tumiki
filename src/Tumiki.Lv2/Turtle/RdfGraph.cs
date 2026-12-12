// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Globalization;

namespace Tumiki.Lv2.Turtle;

public enum RdfKind
{
    Uri,
    Blank,
    Literal,
}

/// <summary>RDF の主語・述語・目的語のどれか。Datatype と Language は、リテラルだけが持つ。</summary>
public sealed record RdfTerm(RdfKind Kind, string Value, string? Datatype = null, string? Language = null)
{
    public static RdfTerm Uri(string uri) => new(RdfKind.Uri, uri);

    public bool IsUri => Kind == RdfKind.Uri;

    public bool IsLiteral => Kind == RdfKind.Literal;

    /// <summary>数値として読む (真偽値は 1 / 0)。読めない・有限でないものは null。</summary>
    public double? AsNumber()
    {
        if (!IsLiteral) return null;
        if (Value is "true") return 1;
        if (Value is "false") return 0;
        return double.TryParse(Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && double.IsFinite(v) ? v : null;
    }

    public override string ToString() => Kind switch { RdfKind.Uri => $"<{Value}>", RdfKind.Blank => $"_:{Value}", _ => $"\"{Value}\"" };
}

/// <summary>Turtle から読んだ文 (主語・述語・目的語) の集まり。同じ文は 1 つにまとめる。</summary>
public sealed class RdfGraph
{
    /// <summary>1 つのグラフに入れる文の数の上限 (細工したファイルで、メモリを使い切らないように)。</summary>
    public const int MaxTriples = 2_000_000;

    readonly Dictionary<RdfTerm, Dictionary<string, List<RdfTerm>>> _subjects = [];
    int _count;
    int _blank;

    public int Count => _count;

    public IEnumerable<RdfTerm> Subjects => _subjects.Keys;

    /// <summary>このグラフの中で重ならない、空白ノードの名前を作る。</summary>
    internal string NewBlank() => $"b{++_blank}";

    internal void Add(RdfTerm subject, string predicate, RdfTerm value)
    {
        if (!_subjects.TryGetValue(subject, out var predicates)) _subjects[subject] = predicates = new(StringComparer.Ordinal);
        if (!predicates.TryGetValue(predicate, out var values)) predicates[predicate] = values = [];
        // 同じ説明が manifest.ttl と本体の .ttl の両方に書かれることが多い。空白ノードは、ファイルごとに別のものなので、比べても一致しない
        if (value.Kind != RdfKind.Blank && values.Count < 256 && values.Contains(value)) return;
        if (++_count > MaxTriples) throw new InvalidDataException("Turtle の文が多すぎます");
        values.Add(value);
    }

    public IReadOnlyList<RdfTerm> Objects(RdfTerm subject, string predicate) =>
        _subjects.TryGetValue(subject, out var predicates) && predicates.TryGetValue(predicate, out var values) ? values : [];

    public RdfTerm? Object(RdfTerm subject, string predicate) => Objects(subject, predicate) is { Count: > 0 } values ? values[0] : null;

    /// <summary>主語のすべての文。</summary>
    public IEnumerable<(string Predicate, RdfTerm Value)> Properties(RdfTerm subject)
    {
        if (!_subjects.TryGetValue(subject, out var predicates)) yield break;
        foreach (var (predicate, values) in predicates)
            foreach (var value in values) yield return (predicate, value);
    }

    public bool Has(RdfTerm subject, string predicate, string uri)
    {
        foreach (var value in Objects(subject, predicate))
            if (value.IsUri && value.Value == uri) return true;
        return false;
    }

    public bool IsA(RdfTerm subject, string type) => Has(subject, Lv2Uris.RdfType, type);

    public double? Number(RdfTerm subject, string predicate) => Object(subject, predicate)?.AsNumber();

    /// <summary>文字列を読む。言語の付いたものが並ぶときは、language (例: ja) に合うもの、言語のないもの、英語、最初のもの、の順に選ぶ。</summary>
    public string? Text(RdfTerm subject, string predicate, string language)
    {
        RdfTerm? plain = null, english = null, first = null;
        foreach (var value in Objects(subject, predicate))
        {
            if (!value.IsLiteral || string.IsNullOrWhiteSpace(value.Value)) continue;
            var lang = value.Language;
            if (lang != null && (lang.Equals(language, StringComparison.OrdinalIgnoreCase) || lang.StartsWith(language + "-", StringComparison.OrdinalIgnoreCase))) return value.Value.Trim();
            if (lang == null) plain ??= value;
            else if (lang.StartsWith("en", StringComparison.OrdinalIgnoreCase)) english ??= value;
            first ??= value;
        }
        return (plain ?? english ?? first)?.Value.Trim();
    }

    /// <summary>コレクション「( … )」の要素。</summary>
    public IReadOnlyList<RdfTerm> List(RdfTerm head)
    {
        var items = new List<RdfTerm>();
        var seen = new HashSet<RdfTerm>();
        while (!(head.IsUri && head.Value == Lv2Uris.RdfNil) && seen.Add(head) && Object(head, Lv2Uris.RdfFirst) is { } item)
        {
            items.Add(item);
            if (Object(head, Lv2Uris.RdfRest) is not { } rest) break;
            head = rest;
        }
        return items;
    }
}
