// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

namespace Tumiki.Plugins;

/// <summary>
/// エディタ窓のプログラムの選択欄を出すかどうかを、プラグインごとに覚える (UserData\programstrip.json)。
/// EditorScaleStore と同じく、プロジェクトには保存しない。利用者が選んでいないプラグインは、ファイルに残さない (既定の規則に従う)。
/// キーは EditorScaleStore.KeyOf を使う。
/// </summary>
public sealed class ProgramStripStore
{
    readonly string _path;
    readonly object _lock = new();
    Dictionary<string, bool> _choices = new(StringComparer.OrdinalIgnoreCase);

    /// <param name="dataDirectory">置き場 (既定: 実行ファイルの隣の UserData)。</param>
    public ProgramStripStore(string? dataDirectory = null)
    {
        _path = Path.Combine(dataDirectory ?? Path.Combine(AppContext.BaseDirectory, "UserData"), "programstrip.json");
        Load();
    }

    /// <summary>利用者が前に選んだ値。選んでいなければ null。</summary>
    public bool? Get(string key)
    {
        lock (_lock) return _choices.TryGetValue(key, out var show) ? show : null;
    }

    public void Set(string key, bool show)
    {
        lock (_lock)
        {
            _choices[key] = show;
            Save();
        }
    }

    void Load()
    {
        try
        {
            var loaded = JsonSettingsFile.Read<Dictionary<string, bool>>(_path);
            if (loaded != null) _choices = new Dictionary<string, bool>(loaded, StringComparer.OrdinalIgnoreCase);
        }
        catch
        {
            // 壊れていたら、既定の規則に戻す (設定が読めなくても、エディタは開けるようにする)
        }
    }

    void Save()
    {
        try
        {
            JsonSettingsFile.Write(_path, _choices);
        }
        catch
        {
            // 保存できなくても、今の窓の表示には影響させない
        }
    }
}
