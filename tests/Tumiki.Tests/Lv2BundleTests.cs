// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using Tumiki.Core.Plugins;
using Tumiki.Lv2;
using Tumiki.Lv2.Turtle;
using Tumiki.Plugins;
using Tumiki.Plugins.Scanning;

namespace Tumiki.Tests;

/// <summary>Turtle (LV2 の説明の書式) の読み取り。</summary>
public class TurtleParserTests
{
    static RdfGraph Parse(string text)
    {
        var graph = new RdfGraph();
        TurtleParser.Parse(text, "file:///C:/plugins/a.lv2/a.ttl", graph);
        return graph;
    }

    static RdfTerm U(string uri) => RdfTerm.Uri(uri);

    [Fact]
    public void 接頭辞と区切りと空白ノードを読む()
    {
        var g = Parse("""
            @prefix ex: <http://example.org/> .
            PREFIX lv2: <http://lv2plug.in/ns/lv2core#>
            # コメント
            ex:p a lv2:Plugin , ex:Other ; # 途中のコメント
                lv2:port [ lv2:index 0 ; lv2:symbol "in" ] , [ lv2:index 1 ; lv2:symbol "out" ; ] ;
                ex:local <manifest.ttl> , <#part> .
            """);
        var p = U("http://example.org/p");
        Assert.True(g.IsA(p, Lv2Uris.Plugin));
        Assert.True(g.IsA(p, "http://example.org/Other"));
        Assert.Equal(["in", "out"], g.Objects(p, Lv2Uris.Port).Select(o => g.Object(o, Lv2Uris.Symbol)!.Value));
        Assert.Equal(["file:///C:/plugins/a.lv2/manifest.ttl", "file:///C:/plugins/a.lv2/a.ttl#part"], g.Objects(p, "http://example.org/local").Select(o => o.Value));
    }

    [Fact]
    public void リテラルの書き方をすべて読む()
    {
        var g = Parse(""""
            @prefix : <http://example.org/> .
            @prefix xsd: <http://www.w3.org/2001/XMLSchema#> .
            :s :n 1 , -2.5 , 1e3 , .5 , true , "7"^^xsd:int ;
               :t "a\"b\n\u3042" , 'single' , """long "quoted"
            text""" ;
               :l "hello"@en , "こんにちは"@ja , "plain" ;
               :c ( 1 2 3 ) ; :e () .
            """");
        var s = U("http://example.org/s");
        Assert.Equal([1, -2.5, 1000, 0.5, 1, 7], g.Objects(s, "http://example.org/n").Select(o => o.AsNumber()!.Value));
        Assert.Equal(["a\"b\nあ", "single", "long \"quoted\"\ntext"], g.Objects(s, "http://example.org/t").Select(o => o.Value.Replace("\r", "")));
        Assert.Equal("こんにちは", g.Text(s, "http://example.org/l", "ja"));
        Assert.Equal("hello", g.Text(s, "http://example.org/l", "en"));
        Assert.Equal("plain", g.Text(s, "http://example.org/l", "fr"));
        Assert.Equal([1, 2, 3], g.List(g.Object(s, "http://example.org/c")!).Select(o => o.AsNumber()!.Value));
        Assert.Empty(g.List(g.Object(s, "http://example.org/e")!));
    }

    [Theory]
    [InlineData("<a> <b> ")]
    [InlineData("<a> <b> \"閉じない .")]
    [InlineData("<a> <b> [ <c> <d> .")]
    [InlineData("<a> x:y <c> .")]
    [InlineData("<a> <b> ( 1 2 .")]
    [InlineData("@prefix x <y> .")]
    public void 壊れたものは例外にする(string text) => Assert.Throws<InvalidDataException>(() => Parse(text));

    [Fact]
    public void 深すぎる入れ子は例外にする() =>
        Assert.Throws<InvalidDataException>(() => Parse("<a> <b> " + string.Concat(Enumerable.Repeat("[ <b> ", 100_000))));
}

/// <summary>バンドルの読み取りとスキャン。.ttl を自分で作るので、プラグインは要らない。</summary>
public sealed class Lv2BundleTests : IDisposable
{
    const string Prefixes = """
        @prefix lv2: <http://lv2plug.in/ns/lv2core#> .
        @prefix atom: <http://lv2plug.in/ns/ext/atom#> .
        @prefix midi: <http://lv2plug.in/ns/ext/midi#> .
        @prefix rdfs: <http://www.w3.org/2000/01/rdf-schema#> .
        @prefix doap: <http://usefulinc.com/ns/doap#> .
        @prefix ui: <http://lv2plug.in/ns/extensions/ui#> .
        @prefix pset: <http://lv2plug.in/ns/ext/presets#> .
        @prefix state: <http://lv2plug.in/ns/ext/state#> .
        @prefix ex: <http://example.org/> .

        """;

    readonly string _root = Path.Combine(AppContext.BaseDirectory, "Lv2BundleTests", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, true);
    }

    string Bundle(string name, string manifest, string? plugin = null)
    {
        var folder = Path.Combine(_root, name);
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "manifest.ttl"), Prefixes + manifest);
        if (plugin != null) File.WriteAllText(Path.Combine(folder, "plugin.ttl"), Prefixes + plugin);
        return folder;
    }

    const string Manifest = "ex:p a lv2:Plugin ; lv2:binary <p.dll> ; rdfs:seeAlso <plugin.ttl> .";

    [Fact]
    public void ポートと値の範囲と種類を読む()
    {
        var path = Bundle("a.lv2", Manifest, """
            ex:p doap:name "Test" ; doap:maintainer [ <http://xmlns.com/foaf/0.1/name> "Someone" ] ;
              lv2:requiredFeature <http://lv2plug.in/ns/ext/urid#map> ;
              lv2:port
                [ a lv2:InputPort , atom:AtomPort ; lv2:index 0 ; lv2:symbol "in" ; lv2:name "In" ; atom:bufferType atom:Sequence ; atom:supports midi:MidiEvent ] ,
                [ a lv2:OutputPort , lv2:AudioPort ; lv2:index 2 ; lv2:symbol "out" ; lv2:name "Out" ] ,
                [ a lv2:InputPort , lv2:ControlPort ; lv2:index 1 ; lv2:symbol "mode" ; lv2:name "Mode" ; lv2:default 2 ; lv2:minimum 0 ; lv2:maximum 5 ;
                  lv2:portProperty lv2:enumeration ; lv2:scalePoint [ rdfs:label "Five" ; <http://www.w3.org/1999/02/22-rdf-syntax-ns#value> 5 ] ,
                    [ rdfs:label "Zero" ; <http://www.w3.org/1999/02/22-rdf-syntax-ns#value> 0 ] , [ rdfs:label "Two" ; <http://www.w3.org/1999/02/22-rdf-syntax-ns#value> 2 ] ] .
            """);
        var info = Assert.Single(Lv2Bundle.Load(path).Plugins);
        Assert.Equal(("Test", "Someone", Lv2Kind.Instrument), (info.Name, info.Vendor, info.Kind));
        Assert.Equal(Path.Combine(path, "p.dll"), info.BinaryPath);
        Assert.Equal(["in", "mode", "out"], info.Ports.Select(p => p.Symbol));
        Assert.True(info.Ports[0].SupportsMidi);

        var mode = new Lv2Parameter("mode", "Mode", info.Ports[1].Value, 48000, 1, -1, 0, 0);
        Assert.Equal(2, mode.Steps);
        Assert.Equal(0.5, mode.Normalize(2));
        Assert.Equal(5, mode.Denormalize(1));
        Assert.Equal("Two", mode.Format(2));
    }

    [Theory]
    [InlineData("", false)]
    [InlineData("<http://lv2plug.in/ns/ext/options#supportedOption> ui:scaleFactor ;", true)]
    [InlineData("<http://lv2plug.in/ns/ext/options#requiredOption> ui:scaleFactor ;", true)]
    public void 画面が表示の倍率を受け取ると宣言しているかを読む(string declaration, bool expected)
    {
        var path = Bundle("a.lv2", Manifest + $"\nex:ui a ui:WindowsUI ; ui:binary <ui.dll> ; {declaration} lv2:optionalFeature ui:noUserResize .",
            "ex:p doap:name \"Test\" ; ui:ui ex:ui .");
        var ui = Assert.Single(Lv2Bundle.Load(path).Plugins).Ui;
        Assert.NotNull(ui);
        Assert.Equal(expected, ui.SupportsScaleFactor);
        Assert.False(ui.CanResize);
    }

    [Fact]
    public void 表示の倍率の宣言は_画面の側だけを見る()
    {
        // x42 (dpl など) は、プラグインの側に書く。手元の dpl の画面は、伝えても倍率を使わないので、選択肢を出さない
        var path = Bundle("a.lv2", Manifest + "\nex:ui a ui:WindowsUI ; ui:binary <ui.dll> .",
            "ex:p doap:name \"Test\" ; <http://lv2plug.in/ns/ext/options#supportedOption> ui:scaleFactor ; ui:ui ex:ui .");
        Assert.False(Assert.Single(Lv2Bundle.Load(path).Plugins).Ui?.SupportsScaleFactor);
    }

    [Theory]
    [InlineData("../other.dll")]
    [InlineData("file:///C:/Windows/System32/user32.dll")]
    [InlineData("file://server/share/p.dll")]
    [InlineData("http://example.org/p.dll")]
    public void バンドルの外のDLLは使わない(string binary)
    {
        var path = Bundle("a.lv2", $"ex:p a lv2:Plugin ; lv2:binary <{binary}> ; rdfs:seeAlso <plugin.ttl> .", "ex:p doap:name \"Test\" .");
        var bundle = Lv2Bundle.Load(path);
        Assert.Empty(bundle.Plugins);
        Assert.Single(bundle.Failures);
        Assert.Null(Lv2Bundle.FindBinary(path, "http://example.org/p"));
    }

    [Fact]
    public void バンドルの外の説明は読まない()
    {
        Bundle("b.lv2", "ex:x a ex:y .", "ex:p doap:name \"Outside\" .");
        var path = Bundle("a.lv2", "ex:p a lv2:Plugin ; lv2:binary <p.dll> ; rdfs:seeAlso <../b.lv2/plugin.ttl> .");
        Assert.Equal("http://example.org/p", Assert.Single(Lv2Bundle.Load(path).Plugins).Name);
    }

    [Fact]
    public void 対応していない機能が必須なら_URIを示して断る()
    {
        var path = Bundle("a.lv2", Manifest, "ex:p lv2:requiredFeature <http://lv2plug.in/ns/ext/buf-size#fixedBlockLength> .");
        var ex = Assert.Throws<NotSupportedException>(() => Lv2Plugin.Load(path, "http://example.org/p", 48000, 512));
        Assert.Contains("buf-size#fixedBlockLength", ex.Message);
    }

    [Fact]
    public async Task スキャンは_DLLのないものと壊れたものを失敗にして_プリセットだけのものは黙って飛ばす()
    {
        Bundle("nodll.lv2", Manifest, "ex:p doap:name \"NoDll\" .");
        Bundle("broken.lv2", "ex:p a [[[ .");
        Bundle("presets.lv2", "ex:one a pset:Preset ; lv2:appliesTo ex:p ; rdfs:label \"One\" .");
        var good = Bundle("good.lv2", Manifest, "ex:p doap:name \"Good\" ; lv2:port [ a lv2:InputPort , lv2:AudioPort ; lv2:index 0 ; lv2:symbol \"i\" ; lv2:name \"i\" ] .");
        // 読み込まないことの確認も兼ねる: プラグインではない普通の DLL を置いても、一覧には出る
        File.Copy(PluginHostPaths.Executable(64), Path.Combine(good, "p.dll"));

        var service = new PluginScanService(dataDirectory: Path.Combine(_root, "data"));
        service.ExtraSearchPaths.Add(_root);
        foreach (var p in service.DefaultVst3SearchPaths().Concat(service.DefaultVst2SearchPaths()).Concat(service.DefaultClapSearchPaths()).Concat(service.DefaultLv2SearchPaths()))
            service.DisabledSearchPaths.Add(p);
        var result = await service.ScanAsync(cancellation: TestContext.Current.CancellationToken);

        var plugin = Assert.Single(result.Plugins, p => p.Format == "LV2");
        Assert.Equal(("Good", PluginKind.Effect, 64, good), (plugin.Name, plugin.Kind, plugin.Bitness, plugin.Path));
        Assert.Equal(["broken.lv2", "nodll.lv2"], result.Failures.Where(f => f.Path.EndsWith(".lv2")).Select(f => Path.GetFileName(f.Path)).Order());

        // キャッシュからも、LV2 として戻る
        Assert.Contains(new PluginScanService(dataDirectory: Path.Combine(_root, "data")).FromCache().Plugins, p => p is { Format: "LV2", Name: "Good" });
    }

    [Fact]
    public void プリセットを隣のバンドルからも集め_値を読む()
    {
        var own = Bundle("a.lv2", Manifest + " ex:own a pset:Preset ; lv2:appliesTo ex:p ; rdfs:seeAlso <plugin.ttl> .", """
            ex:own rdfs:label "Own" ; lv2:port [ lv2:symbol "gain" ; pset:value 0.25 ] ;
              state:state [ ex:text "abc" ; ex:number 42 ; ex:ratio "1.5"^^<http://www.w3.org/2001/XMLSchema#float> ; ex:list ( 1 ex:uri ) ;
                ex:file "sub/x.wav"^^atom:Path ; ex:network "\\\\server\\share\\x.wav"^^atom:Path ] .
            """);
        Bundle("z.lv2", "ex:user a pset:Preset ; lv2:appliesTo ex:p ; rdfs:label \"User\" . ex:no a pset:Preset ; lv2:appliesTo ex:q ; rdfs:label \"No\" .");
        var presets = Lv2Presets.Find(own, "http://example.org/p", TestContext.Current.CancellationToken);
        Assert.Equal(["Own", "User"], presets.Select(p => p.Name));

        var data = Lv2Presets.Read(presets[0]);
        Assert.Equal([("gain", 0.25)], data.Controls);
        Lv2StateValue? Value(string name) => data.Values.Find(v => v.Key == Lv2Urid.Map("http://example.org/" + name));
        Assert.Equal("abc\0"u8.ToArray(), Value("text")!.Data);
        Assert.Equal((Urids.Int, 42), (Value("number")!.Type, BitConverter.ToInt32(Value("number")!.Data)));
        Assert.Equal((Urids.Float, 1.5f), (Value("ratio")!.Type, BitConverter.ToSingle(Value("ratio")!.Data)));
        Assert.Equal(Urids.Tuple, Value("list")!.Type);
        Assert.Equal(Path.Combine(own, "sub", "x.wav") + "\0", System.Text.Encoding.UTF8.GetString(Value("file")!.Data));
        Assert.Null(Value("network"));
    }

    [Fact]
    public void MIDIエフェクトの仮のポートは_MIDIの入出力だけ()
    {
        var ports = PluginNodes.DefaultPortsFor(new PluginInfo(@"C:\x.lv2", "urn:x", "x", "", "", PluginKind.MidiEffect, 64, "LV2"));
        Assert.Equal(["midi", "midiout"], ports.Select(p => p.Id));
    }
}
