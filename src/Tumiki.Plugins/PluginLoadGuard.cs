// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Diagnostics;
using System.Text.Json;
using Tumiki.Core.Logging;

namespace Tumiki.Plugins;

/// <summary>
/// 本体の中でプラグインを読み込んでいるあいだ、その印を <c>UserData\loading\loading-&lt;pid&gt;.json</c> に残す。
/// 読み込みが終われば (成功でも失敗の例外でも) 消す。アプリごと落ちると残るので、次の起動で <see cref="RecoverCrashed"/> が、
/// 動いていないプロセスの印を見つけて、そのプラグインを <see cref="PluginBlockStore"/> に入れる。
/// ブリッジ (別プロセス) の中で落ちても、本体は落ちないので、対象にしない。
/// </summary>
public sealed class PluginLoadGuard
{
    sealed record Entry(string Key, string Name);

    sealed class Data
    {
        public List<Entry> Loading { get; set; } = [];
    }

    static readonly JsonSerializerOptions s_options = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    readonly string _folder;
    readonly int _pid;
    readonly Func<int, bool> _isRunning;
    readonly object _lock = new();
    readonly List<Entry> _inFlight = [];

    /// <param name="dataDirectory">置き場 (例: <c>&lt;exe&gt;\UserData</c>)。</param>
    /// <param name="pid">このプロセスの ID (テスト用に変えられる)。</param>
    /// <param name="isRunning">そのプロセス ID の Tumiki が動いているか (テスト用に変えられる)。</param>
    public PluginLoadGuard(string dataDirectory, int? pid = null, Func<int, bool>? isRunning = null)
    {
        _folder = Path.Combine(dataDirectory, "loading");
        _pid = pid ?? Environment.ProcessId;
        _isRunning = isRunning ?? IsTumikiRunning;
    }

    string OwnFile => Path.Combine(_folder, $"loading-{_pid}.json");

    /// <summary>読み込みを始める。戻り値を、読み込みが終わったら (using で) 捨てる。</summary>
    public IDisposable Begin(string key, string name)
    {
        var entry = new Entry(key, name);
        AppLog.Info("プラグイン", $"読み込みを開始: {name} ({key})");
        lock (_lock)
        {
            _inFlight.Add(entry);
            Write();
        }
        return new Scope(this, entry);
    }

    void End(Entry entry)
    {
        AppLog.Info("プラグイン", $"読み込みを終了: {entry.Name}");
        lock (_lock)
        {
            _inFlight.Remove(entry);
            Write();
        }
    }

    void Write()
    {
        try
        {
            if (_inFlight.Count == 0)
            {
                if (File.Exists(OwnFile)) File.Delete(OwnFile);
                return;
            }
            Directory.CreateDirectory(_folder);
            File.WriteAllText(OwnFile, JsonSerializer.Serialize(new Data { Loading = [.. _inFlight] }, s_options));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 印が書けなくても、読み込みは止めない (記録できないだけ)
        }
    }

    /// <summary>
    /// 動いていないプロセスが残した印を回収する: そのプラグインを <paramref name="blocks"/> に入れて、印を消す。
    /// 入れたプラグインの一覧を返す。このプロセスの印と、動いているプロセスの印は、触らない。
    /// </summary>
    public IReadOnlyList<BlockedPlugin> RecoverCrashed(PluginBlockStore blocks)
    {
        var result = new List<BlockedPlugin>();
        if (!Directory.Exists(_folder)) return result;
        foreach (var file in Directory.GetFiles(_folder, "loading-*.json"))
        {
            var name = Path.GetFileNameWithoutExtension(file);
            if (!int.TryParse(name["loading-".Length..], out var pid) || pid == _pid || _isRunning(pid)) continue;
            try
            {
                var data = JsonSerializer.Deserialize<Data>(File.ReadAllText(file), s_options);
                foreach (var entry in data?.Loading ?? [])
                {
                    AppLog.Error("プラグイン", $"前回の起動中に読み込みで落ちたため、次回から読み込みません: {entry.Name} ({entry.Key})");
                    blocks.Block(entry.Key, entry.Name);
                    result.Add(blocks.All.First(b => string.Equals(b.Key, entry.Key, StringComparison.OrdinalIgnoreCase)));
                }
            }
            catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
            {
                // 壊れた印は、何のプラグインか分からないので、消すだけにする
            }
            try { File.Delete(file); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        return result;
    }

    /// <summary>そのプロセス ID の Tumiki が動いているか (ID が別のプログラムに再利用されていれば、動いていないとみなす)。</summary>
    static bool IsTumikiRunning(int pid)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            using var current = Process.GetCurrentProcess();
            return !process.HasExited && process.ProcessName == current.ProcessName;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            return false;
        }
    }

    sealed class Scope(PluginLoadGuard owner, Entry entry) : IDisposable
    {
        int _done;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _done, 1) == 0) owner.End(entry);
        }
    }
}
