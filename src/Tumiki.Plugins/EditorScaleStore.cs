// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

namespace Tumiki.Plugins;

/// <summary>
/// エディタ窓の表示スケールを、プラグインごとに覚える (UserData\editorscale.json)。
/// DPI の扱いはプラグインの性質なので、どのプロジェクトで使っても同じ設定が効くよう、プロジェクトには保存しない。
/// 自動 (既定) は、ファイルに残さない。
/// </summary>
public sealed class EditorScaleStore
{
    readonly string _path;
    readonly object _lock = new();
    Dictionary<string, string> _modes = new(StringComparer.OrdinalIgnoreCase);

    /// <param name="dataDirectory">置き場 (既定: 実行ファイルの隣の UserData)。</param>
    public EditorScaleStore(string? dataDirectory = null)
    {
        _path = Path.Combine(dataDirectory ?? Path.Combine(AppContext.BaseDirectory, "UserData"), "editorscale.json");
        Load();
    }

    /// <summary>プラグインを見分けるキー (形式、ファイル、プラグインの名前)。</summary>
    public static string KeyOf(IPluginNode node) => $"{node.Format}|{node.FilePath}|{node.Name}";

    /// <summary>覚えている表示スケール (EditorScale の値)。なければ自動。</summary>
    public string Get(string key)
    {
        lock (_lock) return _modes.TryGetValue(key, out var mode) ? EditorScale.Normalize(mode) : EditorScale.Auto;
    }

    public void Set(string key, string mode)
    {
        mode = EditorScale.Normalize(mode);
        lock (_lock)
        {
            if (mode == EditorScale.Auto) _modes.Remove(key);
            else _modes[key] = mode;
            Save();
        }
    }

    void Load()
    {
        try
        {
            var loaded = JsonSettingsFile.Read<Dictionary<string, string>>(_path);
            if (loaded != null) _modes = new Dictionary<string, string>(loaded, StringComparer.OrdinalIgnoreCase);
        }
        catch
        {
            // 壊れていたら、自動に戻す (設定が読めなくても、エディタは開けるようにする)
        }
    }

    void Save()
    {
        try
        {
            JsonSettingsFile.Write(_path, _modes);
        }
        catch
        {
            // 保存できなくても、今の窓の表示には影響させない
        }
    }
}
