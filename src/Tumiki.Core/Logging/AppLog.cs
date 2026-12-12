// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Tumiki.Core.Logging;

public enum LogLevel
{
    Info,
    Warning,
    Error,
}

/// <summary>
/// アプリのログ (<c>&lt;exe&gt;\UserData\logs\tumiki-yyyyMMdd.log</c>)。利用者がメニューでオンにしたときだけ書く (既定はオフ)。
/// 呼ぶ側は、キューに積むだけで戻る (ファイルへは別のスレッドが書く)。オフのときは、何もせずに戻る。
/// <b>オーディオスレッドからは呼ばない</b> (文字列を作るので確保が起きる)。オーディオスレッドの異常は、診断のカウンターに貯めて、画面スレッドの側で書く。
/// ログの失敗 (ディスクがいっぱい、ファイルを開けないなど) は、アプリの動作に影響させない。
/// </summary>
public static class AppLog
{
    const int MaxQueued = 5000;       // 書き手が詰まっても、メモリを使い切らない
    const int KeepDays = 14;          // これより古い日のファイルは、有効にしたときに消す

    static readonly object s_gate = new();
    static BlockingCollection<string>? s_queue;
    static Thread? s_writer;
    static string s_directory = Path.Combine(AppContext.BaseDirectory, "UserData", "logs");
    static string s_settingsPath = Path.Combine(AppContext.BaseDirectory, "UserData", "logsettings.json");
    static volatile bool s_enabled;
    static int s_dropped;

    /// <summary>ログを書いているか。</summary>
    public static bool Enabled => s_enabled;

    /// <summary>ログのフォルダ。</summary>
    public static string LogDirectory => s_directory;

    /// <summary>
    /// 起動のときに呼ぶ。保存してある「オン / オフ」を読み、オンなら書き始める。
    /// テストでは、フォルダと設定のファイルを、専用の場所に変えられる。
    /// </summary>
    public static void Initialize(string? directory = null, string? settingsPath = null)
    {
        if (directory != null) s_directory = directory;
        if (settingsPath != null) s_settingsPath = settingsPath;
        SetEnabled(LoadSetting(), save: false);
    }

    /// <summary>オン / オフを切り替える (設定のファイルにも覚える)。</summary>
    public static void SetEnabled(bool enabled, bool save = true)
    {
        lock (s_gate)
        {
            if (enabled == s_enabled) { if (save) SaveSetting(enabled); return; }
            if (enabled)
            {
                Start();
                s_enabled = true;
                Write(LogLevel.Info, "ログ", "ログの出力を開始しました", null);
            }
            else
            {
                Write(LogLevel.Info, "ログ", "ログの出力を止めました", null);
                s_enabled = false;
                Stop();
            }
        }
        if (save) SaveSetting(enabled);
    }

    public static void Info(string category, string message) => Write(LogLevel.Info, category, message, null);

    public static void Warning(string category, string message) => Write(LogLevel.Warning, category, message, null);

    public static void Error(string category, string message, Exception? exception = null) => Write(LogLevel.Error, category, message, exception);

    /// <summary>キューに残っているものを、ファイルへ書き切る (終了のとき、テストのとき)。</summary>
    public static void Flush()
    {
        // 書き手を止めて、残りを書かせてから、立て直す
        lock (s_gate)
        {
            if (!s_enabled) return;
            s_enabled = false;
            Stop();
            Start();
            s_enabled = true;
        }
    }

    /// <summary>書き込みを終える (アプリの終了のとき)。設定は変えない。</summary>
    public static void Shutdown()
    {
        lock (s_gate)
        {
            if (!s_enabled) return;
            s_enabled = false;
            Stop();
        }
    }

    static void Write(LogLevel level, string category, string message, Exception? exception)
    {
        if (!s_enabled) return;
        try
        {
            var line = Format(DateTime.Now, level, category, message, exception);
            var queue = s_queue;
            if (queue == null || queue.IsAddingCompleted) return;
            if (queue.Count >= MaxQueued) { Interlocked.Increment(ref s_dropped); return; }
            queue.TryAdd(line);
        }
        catch
        {
            // ログのために、アプリを止めない
        }
    }

    /// <summary>1 行の形 (テストのために公開)。例外は、同じ行の後ろに続けて、改行は「 | 」にして 1 行にまとめる。</summary>
    public static string Format(DateTime time, LogLevel level, string category, string message, Exception? exception)
    {
        var text = new StringBuilder();
        text.Append(time.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture));
        text.Append(level switch { LogLevel.Warning => " WARN  ", LogLevel.Error => " ERROR ", _ => " INFO  " });
        text.Append('[').Append(category).Append("] ");
        text.Append(message);
        if (exception != null) text.Append(" | ").Append(exception);
        return text.ToString().ReplaceLineEndings(" | ");
    }

    static void Start()
    {
        try { System.IO.Directory.CreateDirectory(s_directory); }
        catch { return; }
        DeleteOldFiles();
        var queue = new BlockingCollection<string>(new ConcurrentQueue<string>());
        s_queue = queue;
        var directory = s_directory;
        var writer = new Thread(() => Run(queue, directory)) { IsBackground = true, Name = "Tumiki.Log", Priority = ThreadPriority.BelowNormal };
        s_writer = writer;
        writer.Start();
    }

    static void Stop()
    {
        var queue = s_queue;
        var writer = s_writer;
        s_queue = null;
        s_writer = null;
        if (queue == null) return;
        queue.CompleteAdding();
        writer?.Join(TimeSpan.FromSeconds(3));
    }

    static void Run(BlockingCollection<string> queue, string directory)
    {
        StreamWriter? file = null;
        var day = "";
        try
        {
            foreach (var line in queue.GetConsumingEnumerable())
            {
                try
                {
                    var today = DateTime.Now.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
                    if (file == null || today != day)
                    {
                        file?.Dispose();
                        // 複数の Tumiki が同時に動いても、書き込みを邪魔し合わない (共有で開いて、末尾へ足す)
                        var stream = new FileStream(Path.Combine(directory, $"tumiki-{today}.log"), FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
                        file = new StreamWriter(stream, new UTF8Encoding(false));
                        day = today;
                    }
                    file.WriteLine(line);
                    if (queue.Count == 0) file.Flush(); // 続きがなければ、すぐ書く (落ちたときに、直前まで残る)
                }
                catch (IOException) { file?.Dispose(); file = null; }
                catch (UnauthorizedAccessException) { file?.Dispose(); file = null; }
            }
            var dropped = Interlocked.Exchange(ref s_dropped, 0);
            if (dropped > 0) file?.WriteLine(Format(DateTime.Now, LogLevel.Warning, "ログ", $"書き込みが追いつかず、{dropped} 行を捨てました", null));
        }
        finally
        {
            file?.Dispose();
        }
    }

    static void DeleteOldFiles()
    {
        try
        {
            var limit = DateTime.Now.AddDays(-KeepDays);
            foreach (var path in System.IO.Directory.EnumerateFiles(s_directory, "tumiki-*.log"))
                if (File.GetLastWriteTime(path) < limit) File.Delete(path);
        }
        catch
        {
            // 消せなくても、書くのには困らない
        }
    }

    static bool LoadSetting()
    {
        try
        {
            if (!File.Exists(s_settingsPath)) return false;
            using var document = JsonDocument.Parse(File.ReadAllText(s_settingsPath));
            return document.RootElement.TryGetProperty("enabled", out var value) && value.ValueKind == JsonValueKind.True;
        }
        catch
        {
            return false;
        }
    }

    static void SaveSetting(bool enabled)
    {
        try
        {
            System.IO.Directory.CreateDirectory(Path.GetDirectoryName(s_settingsPath)!);
            File.WriteAllText(s_settingsPath, JsonSerializer.Serialize(new { enabled }));
        }
        catch
        {
            // 覚えられなくても、今の動作には影響しない
        }
    }
}
