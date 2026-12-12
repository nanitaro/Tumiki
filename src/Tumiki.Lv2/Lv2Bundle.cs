// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Globalization;
using Tumiki.Lv2.Turtle;

namespace Tumiki.Lv2;

public enum Lv2Kind
{
    Effect,
    Instrument,
    MidiEffect,
    Other,
}

public enum Lv2PortType
{
    Unknown,
    Audio,
    Control,
    Cv,
    Atom,
}

/// <summary>値に付いた名前 (lv2:scalePoint)。</summary>
public sealed record Lv2ScalePoint(double Value, string Label);

/// <summary>値の範囲と見せ方 (制御ポートと、patch のパラメータで共通)。</summary>
public sealed record Lv2ValueInfo(double Minimum, double Maximum, double Default, bool IsInteger, bool IsToggled, bool IsEnumeration, bool IsLogarithmic,
    bool IsSampleRate, IReadOnlyList<Lv2ScalePoint> ScalePoints, string Unit);

public sealed record Lv2PortInfo(int Index, string Symbol, string Name, Lv2PortType Type, bool IsInput, bool IsOptional, Lv2ValueInfo Value, string? Designation,
    bool IsHidden, bool ReportsLatency, bool IsSequence, bool SupportsMidi, bool SupportsTime, bool SupportsPatch, int MinimumSize);

/// <summary>patch:Set で変えるパラメータ (patch:writable / readable に書かれた lv2:Parameter)。Range は atom の型の URI。</summary>
public sealed record Lv2PropertyInfo(string Uri, string Name, string Range, bool IsWritable, Lv2ValueInfo Value);

/// <param name="SupportsScaleFactor">画面が ui:scaleFactor (表示の倍率) を受け取ると宣言しているか (画面の opts:supportedOption / requiredOption)。宣言のない画面に倍率を伝えても効かない。</param>
public sealed record Lv2UiInfo(string Uri, string BinaryPath, string BundlePath, bool CanResize, IReadOnlyList<string> RequiredFeatures, bool SupportsScaleFactor = false);

/// <summary>バンドルの中のプラグイン 1 つの説明。</summary>
public sealed record Lv2PluginInfo(string Uri, string Name, string Vendor, string BundlePath, string BinaryPath, Lv2Kind Kind, IReadOnlyList<string> Classes,
    IReadOnlyList<string> RequiredFeatures, IReadOnlyList<Lv2PortInfo> Ports, IReadOnlyList<Lv2PropertyInfo> Properties, Lv2UiInfo? Ui, bool HasDefaultState)
{
    public bool IsInstrument => Kind == Lv2Kind.Instrument;
}

/// <summary>
/// LV2 のバンドル (manifest.ttl のあるフォルダ) の読み取り。.ttl を読むだけで、DLL は読み込まない。
/// 読み込んでよいかはバンドルのフォルダで決めるので、DLL も .ttl も、バンドルの中にあるものだけを使う
/// (外やネットワークを指すように書かれていても、触らない)。
/// </summary>
public sealed class Lv2Bundle
{
    public const string ManifestName = "manifest.ttl";
    const int MaxPorts = 16384;

    readonly RdfGraph _graph = new();
    readonly HashSet<string> _loaded = new(StringComparer.OrdinalIgnoreCase);
    readonly string _language = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName;

    public string Path { get; }

    internal RdfGraph Graph => _graph;

    Lv2Bundle(string path) => Path = System.IO.Path.TrimEndingDirectorySeparator(System.IO.Path.GetFullPath(path));

    /// <summary>プラグインの説明の一覧 (壊れているものは除く)。</summary>
    public IReadOnlyList<Lv2PluginInfo> Plugins { get; private set; } = [];

    /// <summary>説明を使えなかったプラグイン (URI と理由)。</summary>
    public IReadOnlyList<(string Uri, string Error)> Failures { get; private set; } = [];

    /// <param name="pluginUri">指定すると、そのプラグインだけを読む (ほかのプラグインの大きな .ttl を読まずに済む)。</param>
    public static Lv2Bundle Load(string path, string? pluginUri = null)
    {
        var bundle = new Lv2Bundle(path);
        bundle.LoadFile(System.IO.Path.Combine(bundle.Path, ManifestName));
        var subjects = bundle.PluginSubjects(pluginUri);
        foreach (var subject in subjects) bundle.LoadSeeAlso(subject);

        var plugins = new List<Lv2PluginInfo>();
        var failures = new List<(string, string)>();
        foreach (var subject in subjects)
        {
            try { plugins.Add(bundle.Describe(subject)); }
            catch (InvalidDataException ex) { failures.Add((subject.Value, ex.Message)); }
        }
        bundle.Plugins = plugins;
        bundle.Failures = failures;
        return bundle;
    }

    /// <summary>プラグインの DLL の場所だけを調べる (manifest.ttl だけを読む)。分からなければ null。</summary>
    public static string? FindBinary(string path, string pluginUri)
    {
        try
        {
            var bundle = new Lv2Bundle(path);
            bundle.LoadFile(System.IO.Path.Combine(bundle.Path, ManifestName));
            return bundle.PluginSubjects(pluginUri) is [var subject, ..] ? bundle.LocalFile(bundle._graph.Object(subject, Lv2Uris.Binary)) : null;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    /// <summary>manifest.ttl だけを読む (プリセットを探すため)。</summary>
    internal static Lv2Bundle LoadManifest(string path)
    {
        var bundle = new Lv2Bundle(path);
        bundle.LoadFile(System.IO.Path.Combine(bundle.Path, ManifestName));
        return bundle;
    }

    List<RdfTerm> PluginSubjects(string? uri) =>
        [.. _graph.Subjects.Where(s => s.IsUri && (string.IsNullOrEmpty(uri) || s.Value == uri) && _graph.IsA(s, Lv2Uris.Plugin))];

    void LoadFile(string file)
    {
        if (_loaded.Add(file)) TurtleParser.ParseFile(file, _graph);
    }

    /// <summary>主語の rdfs:seeAlso のファイルを読み足す (バンドルの中の、あるものだけ)。</summary>
    internal void LoadSeeAlso(RdfTerm subject)
    {
        foreach (var reference in _graph.Objects(subject, Lv2Uris.RdfsSeeAlso).ToArray())
            if (LocalFile(reference) is { } file && file.EndsWith(".ttl", StringComparison.OrdinalIgnoreCase) && File.Exists(file)) LoadFile(file);
    }

    /// <summary>URI が指す、バンドルの中のファイル。バンドルの外、ファイルでない URI は null。</summary>
    internal string? LocalFile(RdfTerm? term)
    {
        if (term is not { IsUri: true } || !Uri.TryCreate(term.Value, UriKind.Absolute, out var uri) || !uri.IsFile) return null;
        try
        {
            var full = System.IO.Path.GetFullPath(uri.LocalPath);
            return full.StartsWith(Path + System.IO.Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ? full : null;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or IOException)
        {
            return null;
        }
    }

    Lv2PluginInfo Describe(RdfTerm subject)
    {
        var binaryTerm = _graph.Object(subject, Lv2Uris.Binary) ?? throw new InvalidDataException("lv2:binary がありません");
        var binary = LocalFile(binaryTerm) ?? throw new InvalidDataException($"DLL がバンドルの外を指しています: {binaryTerm.Value}");

        var ports = _graph.Objects(subject, Lv2Uris.Port).Select(DescribePort).OrderBy(p => p.Index).ToList();
        if (ports.Count > MaxPorts) throw new InvalidDataException("ポートが多すぎます");
        for (int i = 0; i < ports.Count; i++)
            if (ports[i].Index != i) throw new InvalidDataException($"ポートの番号が 0 からの連番になっていません ({i} 番)");

        var classes = _graph.Objects(subject, Lv2Uris.RdfType).Where(t => t.IsUri && t.Value != Lv2Uris.Plugin && t.Value.StartsWith(Lv2Uris.Core, StringComparison.Ordinal))
            .Select(t => t.Value[Lv2Uris.Core.Length..]).ToList();
        var name = _graph.Text(subject, Lv2Uris.DoapName, _language) ?? _graph.Text(subject, Lv2Uris.RdfsLabel, _language) ?? subject.Value;
        return new Lv2PluginInfo(subject.Value, name, Vendor(subject), Path, binary, KindOf(subject, ports), classes, Features(subject), ports,
            DescribeProperties(subject), FindUi(subject), _graph.Object(subject, Lv2Uris.StateState) != null);
    }

    string Vendor(RdfTerm subject)
    {
        var subjects = new List<RdfTerm> { subject };
        subjects.AddRange(_graph.Objects(subject, Lv2Uris.Project));
        foreach (var s in subjects)
            foreach (var predicate in new[] { Lv2Uris.DoapMaintainer, Lv2Uris.DoapDeveloper })
                foreach (var person in _graph.Objects(s, predicate))
                    if (_graph.Text(person, Lv2Uris.FoafName, _language) is { } name) return name;
        return "";
    }

    List<string> Features(RdfTerm subject) =>
        [.. _graph.Objects(subject, Lv2Uris.RequiredFeature).Where(t => t.IsUri).Select(t => t.Value)];

    /// <summary>分類に書かれていればそれに従い、なければポートの構成で決める。</summary>
    Lv2Kind KindOf(RdfTerm subject, List<Lv2PortInfo> ports)
    {
        var audioIn = ports.Any(p => p is { Type: Lv2PortType.Audio, IsInput: true });
        var audioOut = ports.Any(p => p is { Type: Lv2PortType.Audio, IsInput: false });
        var midiIn = ports.Any(p => p is { SupportsMidi: true, IsInput: true });
        var midiOut = ports.Any(p => p is { SupportsMidi: true, IsInput: false });
        if (_graph.IsA(subject, Lv2Uris.InstrumentPlugin)) return Lv2Kind.Instrument;
        if (!audioOut && (midiOut || _graph.IsA(subject, Lv2Uris.MidiPlugin)) && !audioIn) return Lv2Kind.MidiEffect;
        if (!audioIn && audioOut && (midiIn || _graph.IsA(subject, Lv2Uris.GeneratorPlugin) || _graph.IsA(subject, Lv2Uris.OscillatorPlugin))) return Lv2Kind.Instrument;
        return audioIn || audioOut ? Lv2Kind.Effect : Lv2Kind.Other;
    }

    Lv2PortInfo DescribePort(RdfTerm port)
    {
        var index = _graph.Number(port, Lv2Uris.Index);
        if (index is not (>= 0 and < MaxPorts)) throw new InvalidDataException("ポートの番号がないか、正しくありません");
        var isInput = _graph.IsA(port, Lv2Uris.InputPort);
        if (!isInput && !_graph.IsA(port, Lv2Uris.OutputPort)) throw new InvalidDataException($"ポート {index} が入力か出力か分かりません");
        var type = _graph.IsA(port, Lv2Uris.AudioPort) ? Lv2PortType.Audio
            : _graph.IsA(port, Lv2Uris.ControlPort) ? Lv2PortType.Control
            : _graph.IsA(port, Lv2Uris.AtomPort) ? Lv2PortType.Atom
            : _graph.IsA(port, Lv2Uris.CvPort) ? Lv2PortType.Cv
            : Lv2PortType.Unknown;
        var symbol = _graph.Object(port, Lv2Uris.Symbol)?.Value ?? $"port{index}";
        var designation = _graph.Object(port, Lv2Uris.Designation)?.Value;
        var bufferType = _graph.Object(port, Lv2Uris.AtomBufferType)?.Value;
        return new Lv2PortInfo((int)index.Value, symbol, _graph.Text(port, Lv2Uris.Name, _language) ?? symbol, type, isInput,
            _graph.Has(port, Lv2Uris.PortProperty, Lv2Uris.ConnectionOptional),
            DescribeValue(port), designation,
            _graph.Has(port, Lv2Uris.PortProperty, Lv2Uris.NotOnGui) || designation is Lv2Uris.Enabled or Lv2Uris.FreeWheeling,
            type == Lv2PortType.Control && !isInput && (_graph.Has(port, Lv2Uris.PortProperty, Lv2Uris.ReportsLatency) || designation == Lv2Uris.Latency),
            type == Lv2PortType.Atom && bufferType is null or Lv2Uris.AtomSequence,
            type == Lv2PortType.Atom && _graph.Has(port, Lv2Uris.AtomSupports, Lv2Uris.MidiEvent),
            type == Lv2PortType.Atom && _graph.Has(port, Lv2Uris.AtomSupports, Lv2Uris.TimePosition),
            type == Lv2PortType.Atom && _graph.Has(port, Lv2Uris.AtomSupports, Lv2Uris.PatchMessage),
            (int)Math.Clamp(_graph.Number(port, Lv2Uris.ResizePortMinimumSize) ?? 0, 0, 16 * 1024 * 1024));
    }

    Lv2ValueInfo DescribeValue(RdfTerm subject)
    {
        var points = new List<Lv2ScalePoint>();
        foreach (var point in _graph.Objects(subject, Lv2Uris.ScalePoint))
            if (_graph.Number(point, Lv2Uris.RdfValue) is { } value) points.Add(new Lv2ScalePoint(value, _graph.Text(point, Lv2Uris.RdfsLabel, _language) ?? ""));
        points.Sort((a, b) => a.Value.CompareTo(b.Value));

        bool Property(string uri) => _graph.Has(subject, Lv2Uris.PortProperty, uri);
        var toggled = Property(Lv2Uris.Toggled);
        var given = _graph.Number(subject, Lv2Uris.Default);
        var minimum = _graph.Number(subject, Lv2Uris.Minimum) ?? Math.Min(0, given ?? 0);
        var maximum = _graph.Number(subject, Lv2Uris.Maximum) ?? Math.Max(minimum + 1, given ?? 1);
        if (toggled) (minimum, maximum) = (0, 1);
        if (maximum < minimum) (minimum, maximum) = (maximum, minimum);
        return new Lv2ValueInfo(minimum, maximum, Math.Clamp(given ?? minimum, minimum, maximum), Property(Lv2Uris.Integer), toggled,
            Property(Lv2Uris.Enumeration) && points.Count > 1, Property(Lv2Uris.Logarithmic), Property(Lv2Uris.SampleRateProperty), points, Unit(subject));
    }

    string Unit(RdfTerm subject)
    {
        if (_graph.Object(subject, Lv2Uris.UnitsUnit) is not { } unit) return "";
        if (_graph.Text(unit, Lv2Uris.UnitsSymbol, _language) is { } symbol) return symbol;
        if (!unit.IsUri || !unit.Value.StartsWith(Lv2Uris.Units, StringComparison.Ordinal)) return "";
        // 単位の定義そのもの (units.ttl) は、プラグインのバンドルには入っていないので、よく使うものだけ決めておく
        return unit.Value[Lv2Uris.Units.Length..] switch
        {
            "db" => "dB",
            "hz" => "Hz",
            "khz" => "kHz",
            "mhz" => "MHz",
            "ms" => "ms",
            "s" => "s",
            "min" => "min",
            "pc" => "%",
            "cent" => "ct",
            "semitone12TET" => "semi",
            "oct" => "oct",
            "degree" => "°",
            "bpm" => "BPM",
            "beat" => "beats",
            "bar" => "bars",
            "frame" => "frames",
            "cm" => "cm",
            "mm" => "mm",
            "m" => "m",
            _ => "",
        };
    }

    List<Lv2PropertyInfo> DescribeProperties(RdfTerm subject)
    {
        var list = new List<Lv2PropertyInfo>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (predicate, writable) in new[] { (Lv2Uris.PatchWritable, true), (Lv2Uris.PatchReadable, false) })
        {
            foreach (var property in _graph.Objects(subject, predicate))
            {
                if (!property.IsUri || _graph.Object(property, Lv2Uris.RdfsRange)?.Value is not { } range || !seen.Add(property.Value)) continue;
                // 数で表せるものだけ (ファイルのパスや文字列は、一覧のつまみでは扱えない)
                if (range is not (Lv2Uris.AtomFloat or Lv2Uris.AtomDouble or Lv2Uris.AtomInt or Lv2Uris.AtomLong or Lv2Uris.AtomBool)) continue;
                var value = DescribeValue(property);
                if (range == Lv2Uris.AtomBool) value = value with { IsToggled = true, Minimum = 0, Maximum = 1, Default = Math.Clamp(value.Default, 0, 1) };
                else if (range is Lv2Uris.AtomInt or Lv2Uris.AtomLong) value = value with { IsInteger = true };
                var name = _graph.Text(property, Lv2Uris.RdfsLabel, _language) ?? _graph.Text(property, Lv2Uris.Name, _language) ?? property.Value;
                list.Add(new Lv2PropertyInfo(property.Value, name, range, writable, value));
            }
        }
        return list;
    }

    /// <summary>Windows の窓に埋め込める画面 (ui:WindowsUI) のうち、使えるもの。</summary>
    Lv2UiInfo? FindUi(RdfTerm subject)
    {
        foreach (var ui in _graph.Objects(subject, Lv2Uris.UiUi).ToArray())
        {
            LoadSeeAlso(ui);
            if (!_graph.IsA(ui, Lv2Uris.UiWindows)) continue;
            if (LocalFile(_graph.Object(ui, Lv2Uris.UiBinary) ?? _graph.Object(ui, Lv2Uris.Binary)) is not { } binary) continue;
            var required = Features(ui);
            if (required.Any(f => !Lv2Features.SupportedByUi(f))) continue;
            var fixedSize = new[] { Lv2Uris.RequiredFeature, Lv2Uris.OptionalFeature, Lv2Uris.PortProperty }
                .Any(p => _graph.Has(ui, p, Lv2Uris.UiNoUserResize) || _graph.Has(ui, p, Lv2Uris.UiFixedSize));
            // 画面の側の宣言だけを見る。x42 (dpl など) はプラグインの側に opts:supportedOption ui:scaleFactor を書くが、
            // 手元の dpl の画面は倍率を使わない (伝えても大きさが変わらない) ので、選択肢を出しても効かない
            var scaleFactor = new[] { Lv2Uris.SupportedOption, Lv2Uris.RequiredOption, Lv2Uris.OptionalFeature, Lv2Uris.RequiredFeature }
                .Any(p => _graph.Has(ui, p, Lv2Uris.UiScaleFactor));
            return new Lv2UiInfo(ui.Value, binary, Path, !fixedSize, required, scaleFactor);
        }
        return null;
    }
}

/// <summary>ホストが用意する機能 (lv2:requiredFeature に書かれていても動かせるもの)。</summary>
public static class Lv2Features
{
    static readonly HashSet<string> s_plugin =
    [
        Lv2Uris.UridMap, Lv2Uris.UridUnmap, Lv2Uris.Options, Lv2Uris.BoundedBlockLength, Lv2Uris.WorkerSchedule, Lv2Uris.LogLog,
        Lv2Uris.StateLoadDefault, Lv2Uris.StateMapPath, Lv2Uris.StateFreePath, Lv2Uris.StateThreadSafeRestore,
        Lv2Uris.IsLive, Lv2Uris.InPlaceBroken, Lv2Uris.HardRtCapable,
    ];

    static readonly HashSet<string> s_ui =
    [
        Lv2Uris.UridMap, Lv2Uris.UridUnmap, Lv2Uris.Options, Lv2Uris.LogLog, Lv2Uris.InstanceAccess, Lv2Uris.DataAccess,
        Lv2Uris.UiParent, Lv2Uris.UiResize, Lv2Uris.UiIdleInterface, Lv2Uris.UiPortMap, Lv2Uris.UiPortSubscribe, Lv2Uris.UiTouch,
        Lv2Uris.UiNoUserResize, Lv2Uris.UiFixedSize, Lv2Uris.UiMakeResident,
    ];

    public static bool SupportedByPlugin(string uri) => s_plugin.Contains(uri);

    public static bool SupportedByUi(string uri) => s_ui.Contains(uri);
}
