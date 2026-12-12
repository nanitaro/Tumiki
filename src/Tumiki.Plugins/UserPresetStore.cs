// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Security.Cryptography;
using System.Text;

namespace Tumiki.Plugins;

/// <summary>
/// ユーザープリセットの保存と読み込みに必要な、プラグインの情報と操作 (プラグインを見分ける形式・ファイル・名前、
/// プリセットのファイルの拡張子、ファイルへの保存と読み込み)。ストアがプラグインそのものに依存しないよう、まとめてある (テストしやすいように)。
/// </summary>
public sealed record PresetSource(string Format, string FilePath, string Name, string Extension, Action<string> Save, Action<string> Load)
{
    /// <summary>プラグインのノードから作る。保存と読み込みは、プラグインの SavePreset / LoadPreset (ブリッジのプラグインも同じ)。</summary>
    public static PresetSource Of(IPluginNode node) => new(
        node.Format, node.FilePath, node.Name,
        node.PresetExtension.Length == 0 ? ".preset" : node.PresetExtension,
        node.SavePreset, node.LoadPreset);
}

/// <summary>
/// ユーザープリセット (名前を付けて保存した、プラグインの状態)。プラグインごとのフォルダに、プラグインのプリセットのファイル
/// (VST3 は .vstpreset、VST2 は .fxp) として置く。保存と読み込みはプラグインに任せるので、ブリッジのプラグインでも同じように使える。
/// 置き場所は <c>&lt;exe&gt;\UserData\presets\&lt;プラグイン名&gt;-&lt;識別の印&gt;\</c>。
/// </summary>
public sealed class UserPresetStore(string rootDirectory)
{
    const int MaxNameLength = 64;

    public string RootDirectory { get; } = rootDirectory;

    /// <summary>そのプラグインのプリセットのフォルダ (まだなくてもよい)。名前が同じでも、ファイルが違うプラグインは、別のフォルダにする。</summary>
    public string FolderFor(PresetSource source)
    {
        var key = $"{source.Format}|{source.FilePath}|{source.Name}".ToLowerInvariant();
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)))[..8];
        var name = SafeName(source.Name);
        return Path.Combine(RootDirectory, $"{(name.Length == 0 ? "plugin" : name)}-{hash}");
    }

    /// <summary>ファイル名に使えない文字を「_」にして、前後の空白とピリオドを除く。長すぎれば切る。</summary>
    public static string SafeName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var cleaned = new string([.. name.Select(c => invalid.Contains(c) || char.IsControl(c) ? '_' : c)]).Trim().Trim('.').Trim();
        return cleaned.Length > MaxNameLength ? cleaned[..MaxNameLength].TrimEnd() : cleaned;
    }

    public string PathFor(PresetSource source, string name) => Path.Combine(FolderFor(source), SafeName(name) + source.Extension);

    /// <summary>保存してあるプリセットの名前 (拡張子なし)。名前の順。</summary>
    public IReadOnlyList<string> List(PresetSource source)
    {
        var folder = FolderFor(source);
        if (!Directory.Exists(folder)) return [];
        return [.. Directory.GetFiles(folder, "*" + source.Extension).Select(Path.GetFileNameWithoutExtension).OfType<string>().Order(StringComparer.CurrentCultureIgnoreCase)];
    }

    public bool Exists(PresetSource source, string name) => File.Exists(PathFor(source, name));

    /// <summary>今の状態を、その名前で保存する (同じ名前があれば上書きする)。名前が使えなければ <see cref="ArgumentException"/>。</summary>
    public void Save(PresetSource source, string name)
    {
        if (SafeName(name).Length == 0) throw new ArgumentException("プリセットの名前を入れてください", nameof(name));
        Directory.CreateDirectory(FolderFor(source));
        var path = PathFor(source, name);
        // 途中で失敗しても、前のプリセットを壊さないよう、一時ファイルに保存してから置き換える
        var temp = path + ".tmp";
        try
        {
            source.Save(temp);
            File.Move(temp, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temp)) File.Delete(temp);
        }
    }

    /// <summary>その名前のプリセットを読み込む。</summary>
    public void Load(PresetSource source, string name)
    {
        var path = PathFor(source, name);
        if (!File.Exists(path)) throw new FileNotFoundException("プリセットが見つかりません", path);
        source.Load(path);
    }

    public void Delete(PresetSource source, string name)
    {
        var path = PathFor(source, name);
        if (File.Exists(path)) File.Delete(path);
    }
}
