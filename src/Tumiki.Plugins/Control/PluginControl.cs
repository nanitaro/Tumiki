// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Collections.Concurrent;

namespace Tumiki.Plugins.Control;

/// <summary>
/// 画面が、プラグインのノードの制御 (プログラムチェンジの状態、MIDI ラーン、作業中かどうか) を扱うための窓口。
/// プロセス内のノードは PluginControl が、別プロセスのノードは代理が、それぞれ実装する。
/// </summary>
public interface IPluginControl
{
    /// <summary>チャンネル 1〜16 ごとの、プログラムチェンジの状態。</summary>
    ChannelProgramStatus[] Snapshot();

    /// <summary>オーディオスレッドの外での作業 (状態の読み込みなど) の最中か。その間、ノードは無音。</summary>
    bool IsBusy { get; }

    /// <summary>オーディオスレッドの外での作業の、直近の失敗。</summary>
    string? LastError { get; }

    /// <summary>次に届いた CC を、このパラメータに割り当てる準備をする。</summary>
    void BeginLearn(string parameterKey);

    void CancelLearn();

    /// <summary>ラーンで覚えた CC があれば取り出す (チャンネルは 0 から)。</summary>
    bool TryTakeLearned(out int channel, out int controller);
}

/// <summary>
/// プラグインのノードが共通で使う、制御の部品。
/// <list type="bullet">
/// <item>プログラムチェンジのルーターと、MIDI ラーンの割り当て表を持つ。</item>
/// <item>プラグインの状態の読み込みなど、オーディオスレッドで行えない作業を、別のスレッドで行う。
///   その間はオーディオスレッドの処理を止め、処理の途中でないことを確かめてから作業する。</item>
/// </list>
/// </summary>
public sealed class PluginControl : IPluginControl
{
    public ChannelProgramStatus[] Snapshot() => Router.Snapshot();

    public void BeginLearn(string parameterKey) => Learn.BeginLearn(parameterKey);

    public void CancelLearn() => Learn.CancelLearn();

    public bool TryTakeLearned(out int channel, out int controller) => Learn.TryTakeLearned(out channel, out controller);

    readonly SynchronizationContext? _context = SynchronizationContext.Current;
    int _suspend;
    int _inProcess;
    string? _lastError;

    public ProgramChangeRouter Router { get; } = new();

    public MidiLearnMap Learn { get; } = new();

    /// <summary>オーディオスレッドの外での作業の、直近の失敗 (画面に出す)。</summary>
    public string? LastError => Volatile.Read(ref _lastError);

    /// <summary>オーディオスレッドの外での作業中か (その間、ノードは無音)。</summary>
    public bool IsBusy => Volatile.Read(ref _suspend) != 0;

    /// <summary>プラグインの処理を始めてよいか調べ、よければ処理中の印を付ける (オーディオスレッド)。false なら今回は処理しない。</summary>
    public bool TryEnterProcess()
    {
        if (Volatile.Read(ref _suspend) != 0) return false;
        Volatile.Write(ref _inProcess, 1);
        if (Volatile.Read(ref _suspend) != 0)
        {
            Volatile.Write(ref _inProcess, 0);
            return false;
        }
        return true;
    }

    public void ExitProcess() => Volatile.Write(ref _inProcess, 0);

    /// <summary>オーディオスレッドの処理を止めた状態で action を実行する (オーディオスレッド以外から)。失敗は LastError に記録する。</summary>
    public void RunSuspended(Action action)
    {
        try
        {
            RunSuspendedOrThrow(action);
            Volatile.Write(ref _lastError, null);
        }
        catch (Exception ex)
        {
            Volatile.Write(ref _lastError, ex.Message);
        }
    }

    /// <summary>オーディオスレッドの処理を止めた状態で action を実行する。失敗は例外のまま返す (画面からの操作用)。</summary>
    public void RunSuspendedOrThrow(Action action)
    {
        Interlocked.Increment(ref _suspend);
        try
        {
            // オーディオスレッドが処理の途中なら、終わるのを待つ (1 ブロックは数 ms なので、長くは待たない)
            SpinWait.SpinUntil(() => Volatile.Read(ref _inProcess) == 0, TimeSpan.FromSeconds(2));
            action();
        }
        finally
        {
            Interlocked.Decrement(ref _suspend);
        }
    }

    /// <summary>
    /// オーディオスレッドの処理を止めた状態で func を実行する。処理が timeout のうちに終わらなければ、func を呼ばずに false を返す。
    /// 状態の書き出し (getState / effGetChunk) に使う: S-MU2000 は、process の中で止まっている間に getState を呼ぶと、
    /// 両方がプラグインの中で待ち合って、二度と戻らなかった (パッチの高速な切り替えで再現)。待ちきれないときは、呼ばないで諦める。
    /// </summary>
    public bool TryRunSuspended<T>(Func<T> func, TimeSpan timeout, out T? result)
    {
        Interlocked.Increment(ref _suspend);
        try
        {
            if (!SpinWait.SpinUntil(() => Volatile.Read(ref _inProcess) == 0, timeout))
            {
                result = default;
                return false;
            }
            result = func();
            return true;
        }
        finally
        {
            Interlocked.Decrement(ref _suspend);
        }
    }

    /// <summary>オーディオスレッドの外で行う作業 (SetProgram、マップの読み込み) を実際に行う関数。ノードが最初に登録する。</summary>
    public Action<ProgramDecision>? DecisionHandler { get; set; }

    /// <summary>
    /// オーディオスレッドから、別のスレッドでの作業を頼む。判断は構造体のまま待ち行列に積むので、クロージャを作らない。
    /// 作業はノードを作ったスレッド (画面スレッド) で、オーディオスレッドの処理を止めた状態で行う。
    /// 画面スレッドがなければ (テストなど) 作業用のスレッドで行う。
    /// </summary>
    public void Post(in ProgramDecision decision) => PluginWorker.Enqueue(this, decision);

    internal void Execute(ProgramDecision decision)
    {
        var handler = DecisionHandler;
        if (handler == null) return;
        if (_context != null) _context.Post(static s => { var (c, h, d) = ((PluginControl, Action<ProgramDecision>, ProgramDecision))s!; c.RunSuspended(() => h(d)); }, (this, handler, decision));
        else RunSuspended(() => handler(decision));
    }
}

/// <summary>
/// オーディオスレッドから頼まれた作業を受け取って振り分ける、共有の作業スレッド。
/// オーディオスレッドは待ち行列に積むだけにして、画面スレッドへの受け渡し (メモリを確保する) はこのスレッドで行う。
/// </summary>
internal static class PluginWorker
{
    static readonly ConcurrentQueue<(PluginControl Control, ProgramDecision Decision)> s_queue = new();
    static readonly AutoResetEvent s_signal = new(false);
    static readonly Thread s_thread = StartThread();

    static Thread StartThread()
    {
        var thread = new Thread(Loop) { IsBackground = true, Name = "プラグインの作業" };
        thread.Start();
        return thread;
    }

    public static void Enqueue(PluginControl control, in ProgramDecision decision)
    {
        _ = s_thread;
        s_queue.Enqueue((control, decision));
        s_signal.Set();
    }

    static void Loop()
    {
        while (true)
        {
            s_signal.WaitOne();
            while (s_queue.TryDequeue(out var item)) item.Control.Execute(item.Decision);
        }
    }
}
