// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using Tumiki.Lv2.Turtle;

namespace Tumiki.Lv2;

public sealed record Lv2PresetInfo(string Uri, string Name, string BundlePath);

/// <summary>プリセット (pset:Preset) を探して読む。.ttl を読むだけで、プラグインには触らない。</summary>
public static class Lv2Presets
{
    const int MaxDepth = 32;

    /// <summary>
    /// プラグインのプリセットを集める。場所は、プラグインのバンドル、同じフォルダにあるほかのバンドル、利用者のフォルダ (%APPDATA%\LV2)。
    /// 読めないバンドルは飛ばす。
    /// </summary>
    public static IReadOnlyList<Lv2PresetInfo> Find(string bundlePath, string pluginUri, CancellationToken cancellation = default)
    {
        var own = Path.TrimEndingDirectorySeparator(Path.GetFullPath(bundlePath));
        var folders = new List<string> { own };
        foreach (var root in new[] { Path.GetDirectoryName(own), UserFolder })
        {
            if (string.IsNullOrEmpty(root) || !Directory.Exists(root)) continue;
            try { folders.AddRange(Directory.EnumerateDirectories(root, "*.lv2").Order(StringComparer.OrdinalIgnoreCase)); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }

        var presets = new List<Lv2PresetInfo>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var language = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName;
        foreach (var folder in folders.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            cancellation.ThrowIfCancellationRequested();
            if (!File.Exists(Path.Combine(folder, Lv2Bundle.ManifestName))) continue;
            try
            {
                var bundle = Lv2Bundle.LoadManifest(folder);
                var graph = bundle.Graph;
                foreach (var subject in graph.Subjects.Where(s => s.IsUri && graph.IsA(s, Lv2Uris.Preset) && graph.Has(s, Lv2Uris.AppliesTo, pluginUri)).ToArray())
                {
                    var name = graph.Text(subject, Lv2Uris.RdfsLabel, language);
                    if (name == null)
                    {
                        // 名前が、プリセットのファイルの方にだけあることがある
                        bundle.LoadSeeAlso(subject);
                        name = graph.Text(subject, Lv2Uris.RdfsLabel, language);
                    }
                    if (seen.Add(subject.Value)) presets.Add(new Lv2PresetInfo(subject.Value, name ?? subject.Value, folder));
                }
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
            {
            }
        }
        return presets;
    }

    static string UserFolder => Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData) is { Length: > 0 } root ? Path.Combine(root, "LV2") : "";

    internal static Lv2StateData Read(Lv2PresetInfo preset)
    {
        var bundle = Lv2Bundle.LoadManifest(preset.BundlePath);
        var subject = RdfTerm.Uri(preset.Uri);
        bundle.LoadSeeAlso(subject);
        var graph = bundle.Graph;
        var data = new Lv2StateData();
        foreach (var port in graph.Objects(subject, Lv2Uris.Port))
            if (graph.Object(port, Lv2Uris.Symbol)?.Value is { } symbol && (graph.Number(port, Lv2Uris.PresetValue) ?? graph.Number(port, Lv2Uris.Default)) is { } value)
                data.Controls.Add((symbol, value));
        ReadState(bundle, subject, data);
        if (data.Controls.Count == 0 && data.Values.Count == 0) throw new InvalidDataException($"プリセットの中身がありません: {preset.Name}");
        return data;
    }

    /// <summary>プラグインの説明に書かれた、既定の状態。</summary>
    internal static Lv2StateData ReadDefaultState(Lv2Bundle bundle, string pluginUri)
    {
        var data = new Lv2StateData();
        ReadState(bundle, RdfTerm.Uri(pluginUri), data);
        return data;
    }

    static void ReadState(Lv2Bundle bundle, RdfTerm subject, Lv2StateData data)
    {
        foreach (var state in bundle.Graph.Objects(subject, Lv2Uris.StateState))
            foreach (var (key, term) in bundle.Graph.Properties(state))
                if (Convert(bundle, term, 0) is { } value)
                    data.Values.Add(new Lv2StateValue(Lv2Urid.Map(key), value.Type, (uint)(Interop.Lv2StateFlags.IsPod | Interop.Lv2StateFlags.IsPortable), value.Body));
    }

    // ---- Turtle の値を atom にする (lilv / sratom と同じ対応) ----

    static (uint Type, byte[] Body)? Convert(Lv2Bundle bundle, RdfTerm term, int depth)
    {
        if (depth > MaxDepth) return null;
        return term.Kind switch
        {
            RdfKind.Literal => Literal(bundle, term),
            RdfKind.Uri when term.Value == Lv2Uris.RdfNil => (Urids.Tuple, []),
            RdfKind.Uri when term.Value.StartsWith("file:", StringComparison.OrdinalIgnoreCase) => bundle.LocalFile(term) is { } file ? (Urids.Path, Text(file)) : null,
            RdfKind.Uri => (Urids.Urid, Bytes(Lv2Urid.Map(term.Value))),
            _ => Node(bundle, term, depth),
        };
    }

    static (uint Type, byte[] Body)? Literal(Lv2Bundle bundle, RdfTerm term)
    {
        switch (term.Datatype)
        {
            case Lv2Uris.XsdInteger or Lv2Uris.XsdInt or Lv2Uris.AtomInt:
                return int.TryParse(term.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var i) ? (Urids.Int, Bytes(i)) : null;
            case Lv2Uris.XsdLong or Lv2Uris.AtomLong:
                return long.TryParse(term.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var l) ? (Urids.Long, Bytes(l)) : null;
            case Lv2Uris.XsdFloat or Lv2Uris.AtomFloat:
                return term.AsNumber() is { } f ? (Urids.Float, Bytes((float)f)) : null;
            case Lv2Uris.XsdDecimal or Lv2Uris.XsdDouble or Lv2Uris.AtomDouble:
                return term.AsNumber() is { } d ? (Urids.Double, Bytes(d)) : null;
            case Lv2Uris.XsdBoolean or Lv2Uris.AtomBool:
                return (Urids.Bool, Bytes(term.Value is "true" or "1" ? 1 : 0));
            case Lv2Uris.XsdBase64:
                try { return (Urids.Chunk, System.Convert.FromBase64String(term.Value)); }
                catch (FormatException) { return null; }
            case Lv2Uris.AtomPath:
                return LocalPath(bundle, term.Value) is { } path ? (Urids.Path, Text(path)) : null;
            case Lv2Uris.AtomUri:
                return (Urids.Uri, Text(term.Value));
            default:
                return (Urids.String, Text(term.Value));
        }
    }

    /// <summary>プリセットに書かれたパス。相対パスはバンドルが基準。ネットワークの場所は、開くと接続しに行くので、渡さない。</summary>
    static string? LocalPath(Lv2Bundle bundle, string value)
    {
        try
        {
            var full = Path.GetFullPath(value, bundle.Path);
            var inside = full.StartsWith(bundle.Path + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
            return inside || full.Length > 2 && char.IsAsciiLetter(full[0]) && full[1] == ':' ? full : null;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or IOException)
        {
            return null;
        }
    }

    static (uint Type, byte[] Body)? Node(Lv2Bundle bundle, RdfTerm node, int depth)
    {
        var graph = bundle.Graph;
        if (graph.Object(node, Lv2Uris.RdfFirst) != null) return (Urids.Tuple, Tuple(bundle, graph.List(node), depth));
        var type = graph.Object(node, Lv2Uris.RdfType);
        var value = graph.Object(node, Lv2Uris.RdfValue);
        if (type is { Value: Lv2Uris.AtomTuple } && value != null) return (Urids.Tuple, Tuple(bundle, graph.List(value), depth));
        if (type is { Value: Lv2Uris.AtomVector } && value != null && graph.Object(node, Lv2Uris.AtomChildType)?.Value is { } child) return Vector(graph.List(value), child);
        if (type is { IsUri: true } && value is { IsLiteral: true } && graph.Properties(node).Count() == 2)
        {
            // [ a 型 ; rdf:value "…"^^xsd:base64Binary ] は、その型の中身そのもの
            if (Literal(bundle, value) is not { } plain) return null;
            return (Lv2Urid.Map(type.Value), plain.Body);
        }

        using var body = new MemoryStream();
        body.Write(Bytes(0u));
        body.Write(Bytes(type is { IsUri: true } ? Lv2Urid.Map(type.Value) : 0u));
        foreach (var (key, term) in graph.Properties(node))
        {
            if (key == Lv2Uris.RdfType || Convert(bundle, term, depth + 1) is not { } item) continue;
            body.Write(Bytes(Lv2Urid.Map(key)));
            body.Write(Bytes(0u));
            WriteAtom(body, item.Type, item.Body);
        }
        return (Urids.Object, body.ToArray());
    }

    static byte[] Tuple(Lv2Bundle bundle, IReadOnlyList<RdfTerm> items, int depth)
    {
        using var body = new MemoryStream();
        foreach (var term in items)
            if (Convert(bundle, term, depth + 1) is { } item) WriteAtom(body, item.Type, item.Body);
        return body.ToArray();
    }

    static (uint, byte[])? Vector(IReadOnlyList<RdfTerm> items, string childType)
    {
        Func<double, byte[]>? write = childType switch
        {
            Lv2Uris.AtomFloat => v => Bytes((float)v),
            Lv2Uris.AtomDouble => v => Bytes(v),
            Lv2Uris.AtomInt => v => Bytes((int)v),
            Lv2Uris.AtomBool => v => Bytes(v != 0 ? 1 : 0),
            Lv2Uris.AtomLong => v => Bytes((long)v),
            _ => null,
        };
        if (write == null) return null;
        using var body = new MemoryStream();
        body.Write(Bytes(write(0).Length));
        body.Write(Bytes(Lv2Urid.Map(childType)));
        foreach (var item in items) body.Write(write(item.AsNumber() ?? 0));
        return (Urids.Vector, body.ToArray());
    }

    static void WriteAtom(MemoryStream stream, uint type, byte[] body)
    {
        stream.Write(Bytes(body.Length));
        stream.Write(Bytes(type));
        stream.Write(body);
        while (stream.Length % 8 != 0) stream.WriteByte(0);
    }

    /// <summary>0 で終わる UTF-8 (atom の String / Path / URI は、終わりの 0 も大きさに含む)。</summary>
    static byte[] Text(string value) => [.. Encoding.UTF8.GetBytes(value), 0];

    static byte[] Bytes<T>(T value) where T : unmanaged
    {
        var bytes = new byte[Marshal.SizeOf<T>()];
        MemoryMarshal.Write(bytes, value);
        return bytes;
    }
}
