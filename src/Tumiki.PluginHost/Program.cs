// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

// プラグインを読み込む作業を、アプリ本体とは別のプロセスで行うための実行ファイル。
//   --scan <path>       : .vst3 を開いてクラスの一覧を JSON で標準出力へ出す。
//   --scan-vst2 <path>  : VST2 の .dll を開いて、プラグイン (シェルなら中の全部) の一覧を JSON で標準出力へ出す。
//   --scan-clap <path>  : .clap を開いて、中のプラグインの一覧を JSON で標準出力へ出す (プラグインは作らず、説明だけを読む)。
//   --probe-editor <path> <classId> : .vst3 のクラス 1 つのエディタを、見えない窓に載せて外し、エディタを持つかを標準出力へ出す。
// プラグインは読み込むだけで落ちたり固まったりすることがあるため、スキャンは必ずこの exe で行う。
// 32bit のプラグインは、このプロジェクトを x86 でビルドしたものが読み込む。

using System.Text;
using System.Text.Json;
using NAudio.Vst3;
using Tumiki.Clap;
using Tumiki.Core.Localization;
using Tumiki.Core.Plugins;
using Tumiki.Vst2;

Console.OutputEncoding = new UTF8Encoding(false);

// 表示言語は、本体が決めたものを環境変数で受け取る (エディタ窓のメニューなどを本体とそろえる)
if (Environment.GetEnvironmentVariable(UiLanguage.EnvironmentVariable) is { Length: > 0 } uiCulture)
    UiLanguage.Apply(uiCulture);

// ブリッジ: プラグイン 1 つを、本体とは別のプロセスで動かす (32bit のプラグインは、x86 のこの実行ファイルで)
if (args.Length >= 2 && args[0] == "--bridge")
{
    return Tumiki.PluginHost.BridgeHost.Run(args[1]);
}

if (args.Length >= 3 && args[0] == "--probe-editor")
{
    Tumiki.PluginHost.EditorProbe.Run(args[1], args[2]);
    return 0;
}

if (args.Length >= 2 && args[0] is "--scan" or "--scan-vst2" or "--scan-clap")
{
    try
    {
        var classes = args[0] switch
        {
            "--scan" => ScanVst3(args[1]),
            "--scan-vst2" => ScanVst2(args[1]),
            _ => ScanClap(args[1]),
        };
        // プラグインが読み込み中に標準出力へ文字を書くことがある (Hyper Canvas はプログラム名の一覧を出す)。
        // 結果の JSON は改行のあとの最終行に置き、受け取る側は最終行だけを読む。
        Console.Out.Write("\n" + JsonSerializer.Serialize(classes));
        return 0;
    }
    catch (Exception ex)
    {
        Console.Error.Write(ex.Message);
        return 1;
    }
}

Console.Error.Write("usage: Tumiki.PluginHost --scan <path-to-.vst3> | --scan-vst2 <path-to-.dll> | --scan-clap <path-to-.clap> | --probe-editor <path-to-.vst3> <class-id> | --bridge <session-id>");
return 2;

static List<PluginClassEntry> ScanClap(string path)
{
    using var module = ClapModule.Acquire(path);
    return module.GetDescriptors()
        .Select(d => new PluginClassEntry(
            d.Id,
            string.IsNullOrWhiteSpace(d.Name) ? d.Id : d.Name,
            d.Vendor,
            string.Join("|", d.Features),
            d.IsInstrument ? PluginKind.Instrument : d.IsNoteEffect ? PluginKind.MidiEffect : d.IsAudioEffect ? PluginKind.Effect : PluginKind.Other))
        .ToList();
}

static List<PluginClassEntry> ScanVst3(string path)
{
    using var module = Vst3Module.Load(path);
    var vendor = module.GetFactoryInfo().Vendor ?? "";
    return module.GetClasses()
        .Where(c => c.IsAudioModule)
        .Select(c => new PluginClassEntry(
            c.ClassId,
            c.Name,
            string.IsNullOrWhiteSpace(c.Vendor) ? vendor : c.Vendor,
            c.SubCategories ?? "",
            c.IsInstrument ? PluginKind.Instrument : c.IsEffect ? PluginKind.Effect : PluginKind.Other))
        .ToList();
}

static List<PluginClassEntry> ScanVst2(string path)
{
    using var plugin = Vst2Plugin.Load(path);
    var traits = plugin.GetTraits();
    if (traits.IsOffline) return [];
    if (!traits.IsContainer) return [Describe(plugin, traits, path, classId: "0")];

    // シェル: 中のプラグインを順に問い合わせ、1 つずつ読み込んで性格を調べる
    var entries = new List<PluginClassEntry>();
    foreach (var (id, name) in plugin.EnumerateShell())
    {
        try
        {
            using var child = Vst2Plugin.Load(path, id);
            var childTraits = child.GetTraits();
            if (!childTraits.IsOffline) entries.Add(Describe(child, childTraits, path, id.ToString(), name));
        }
        catch
        {
            // 1 つ読めなくても、ほかのプラグインは一覧に入れる
        }
    }
    return entries;
}

static PluginClassEntry Describe(Vst2Plugin plugin, Vst2Traits traits, string path, string classId, string? shellName = null)
{
    var name = new[] { shellName, plugin.EffectName, plugin.ProductName, System.IO.Path.GetFileNameWithoutExtension(path) }
        .First(s => !string.IsNullOrWhiteSpace(s))!;
    var kind = traits.IsInstrument || traits.IsGenerator ? PluginKind.Instrument
        : traits.IsMidiEffect ? PluginKind.MidiEffect
        : PluginKind.Effect;
    return new PluginClassEntry(classId, name, plugin.VendorName, traits.Category.ToString(), kind);
}
