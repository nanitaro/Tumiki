// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Diagnostics;
using Tumiki.Audio.Diagnostics;

namespace Tumiki.Audio.Engine;

/// <summary>ブロックの前後でデバイスとの受け渡しをする仕組み (オーディオスレッドから呼ばれる)。</summary>
public interface IBlockHook
{
    void BeginBlock(int frames, long startTimestamp);

    void EndBlock(int frames);

    /// <summary>出力のバッファ (デバイスへ渡す前) に、ゲインを掛ける: ブロックの中で、from から to へ直線で変える。パッチの切り替えのフェード用。</summary>
    void ApplyOutputGain(float from, float to, int frames) { }
}

/// <summary>
/// ブロックごとに、グラフの処理の前後で動く仕組み (オーディオスレッドから呼ばれる)。パッチの切り替えの監視、MIDI クロックの送出と追従に使う。
/// </summary>
public interface IEngineTap
{
    /// <summary>デバイスから入力を取り出したあと、トランスポートの状態を決める前 (外部のクロックに合わせて、テンポや位置を変えるため)。</summary>
    void BeforeTransport(int frames, Transport transport);

    /// <summary>グラフを処理したあと、デバイスへ送る前。state は、このブロックの先頭のトランスポートの状態。</summary>
    void AfterBlock(int frames, in TransportState state);
}

/// <summary>
/// 実行プランを 1 ブロックずつ処理する。ProcessBlock はマスターデバイスのコールバック (オーディオスレッド) から呼ばれ、
/// プランの差し替えと、使い終わったオブジェクトの破棄は画面スレッドから行う。
/// </summary>
public sealed class AudioEngine
{
    RenderPlan? _plan;
    IBlockHook? _hook;
    IEngineTap[] _taps = [];
    long _blockCounter;
    double _load;
    public AudioDiagnosticSource? Diagnostics { get; set; }
    readonly List<(long Block, IDisposable Item)> _retired = [];

    public RenderPlan? Plan => Volatile.Read(ref _plan);

    /// <summary>処理したブロックの数。</summary>
    public long BlockCounter => Interlocked.Read(ref _blockCounter);

    /// <summary>
    /// 処理時間 ÷ ブロックの時間 (0〜1 以上)。指数移動平均。CPU 使用率ではない
    /// (オーディオスレッド 1 本の実時間で測るので、ブリッジの待ちや OS に止められた時間も入る)。
    /// </summary>
    public double Load => Volatile.Read(ref _load);

    public bool IsRunning { get; set; }

    /// <summary>出力全体のゲインのランプ (パッチの切り替えのフェード)。</summary>
    public OutputGainRamp OutputGain { get; } = new();

    /// <summary>テンポと再生の状態 (グラフ全体で共有する)。</summary>
    public Transport Transport { get; } = new();

    public void SetHook(IBlockHook? hook) => Volatile.Write(ref _hook, hook);

    /// <summary>グラフの処理の前後で動く仕組みを差し替える (パッチの切り替えの監視、MIDI クロックなど)。</summary>
    public void SetTaps(IEngineTap[] taps) => Volatile.Write(ref _taps, taps);

    /// <summary>プランを差し替える。古いプランは返す (破棄は不要。参照するノードは別に管理する)。</summary>
    public RenderPlan? SetPlan(RenderPlan? plan) => Interlocked.Exchange(ref _plan, plan);

    /// <summary>オーディオスレッドが使い終わるのを待ってから破棄する。</summary>
    public void Retire(IDisposable item)
    {
        lock (_retired) _retired.Add((BlockCounter, item));
        if (!IsRunning) CollectRetired();
    }

    /// <summary>
    /// 破棄を待っているオブジェクトのうち、差し替えた後にブロックが 2 回以上処理されたもの
    /// (またはエンジンが止まっている場合はすべて) を破棄する。画面スレッドのタイマーから呼ぶ。
    /// </summary>
    public void CollectRetired()
    {
        List<IDisposable> toDispose;
        lock (_retired)
        {
            var now = BlockCounter;
            toDispose = _retired.Where(r => !IsRunning || now - r.Block >= 2).Select(r => r.Item).ToList();
            _retired.RemoveAll(r => toDispose.Contains(r.Item));
        }
        foreach (var item in toDispose)
        {
            try { item.Dispose(); } catch { /* 破棄の失敗は無視する */ }
            if (item is ILargeMemoryNode) RequestMemoryReclaim();
        }
    }

    int _reclaimRequested;

    /// <summary>大きなデータを持つノードを捨てた。エンジンが止まっているときの <see cref="ReclaimMemoryIfRequested"/> で、メモリを OS へ返す。</summary>
    public void RequestMemoryReclaim() => Volatile.Write(ref _reclaimRequested, 1);

    internal bool IsMemoryReclaimRequested => Volatile.Read(ref _reclaimRequested) != 0;

    /// <summary>
    /// 要求があり、エンジンが止まっていれば、メモリを OS へ返す。画面スレッドのタイマーから呼ぶ。動作中は何もせず、要求を残す
    /// (止めるとき、音が途切れるため。止まってから、次の呼び出しで返す)。ノードをいくつ捨てても、1 回にまとまる。
    /// </summary>
    public void ReclaimMemoryIfRequested()
    {
        if (IsRunning || Interlocked.Exchange(ref _reclaimRequested, 0) == 0) return;
        GC.Collect(2, GCCollectionMode.Aggressive, blocking: true, compacting: true);
    }

    /// <summary>
    /// いますぐ、メモリを OS へ返す (プロジェクトを開く・新規にするとき。動作中でも行う。止まる時間は、ヒープが小さければ数十 ms)。
    /// 捨てた配列は、普通の強制 GC で回収されても、ランタイムが OS へ返すのは遅れる (数秒かかる、GC が起きなければ返らない)。
    /// Aggressive は、その場で返す (実測で、514 MB が 122 MB に下がった)。
    /// </summary>
    public void ReclaimMemoryNow()
    {
        Interlocked.Exchange(ref _reclaimRequested, 0);
        GC.Collect(2, GCCollectionMode.Aggressive, blocking: true, compacting: true);
    }

    /// <summary>1 ブロックを処理する (オーディオスレッド)。</summary>
    public void ProcessBlock(int frames, int sampleRate)
    {
        var start = Stopwatch.GetTimestamp();
        var hook = Volatile.Read(ref _hook);
        hook?.BeginBlock(frames, start);
        var taps = Volatile.Read(ref _taps);
        foreach (var tap in taps) tap.BeforeTransport(frames, Transport);
        var state = Transport.Begin();
        Volatile.Read(ref _plan)?.Process(frames, state);
        Transport.Advance(frames, sampleRate);
        foreach (var tap in taps) tap.AfterBlock(frames, state);
        if (OutputGain.Next(frames, sampleRate, out var gainFrom, out var gainTo)) hook?.ApplyOutputGain(gainFrom, gainTo, frames);
        hook?.EndBlock(frames);
        Interlocked.Increment(ref _blockCounter);

        var elapsedTicks = Stopwatch.GetTimestamp() - start;
        var elapsed = (double)elapsedTicks / Stopwatch.Frequency;
        var blockSeconds = (double)frames / sampleRate;
        // 1 ブロックの最大処理時間は、詳細欄の参考に覚える。超過かどうかは、ここでは決めない (ObserveCallback を参照)。
        Diagnostics?.ObserveProcessingTicks(elapsedTicks);
        Volatile.Write(ref _load, _load * 0.95 + elapsed / blockSeconds * 0.05);
    }

    /// <summary>
    /// デバイスのコールバック 1 回分 (frames を用意するために、ブロックを続けて回した時間) を知らせる。
    /// 間に合ったかどうかの締め切りは、1 ブロックの長さではなく、デバイスが求めた frames の長さ。
    /// ブロック長がコールバックより短いと (例: 32 フレームのブロックを 10 ms のコールバックで 15 回)、
    /// 1 ブロックだけ遅くても、合計が間に合えば音は切れないので、1 ブロック単位で数えると誤報になる。
    /// </summary>
    public void ObserveCallback(long elapsedTicks, int frames, int sampleRate)
    {
        if (frames <= 0 || sampleRate <= 0) return;
        var elapsed = (double)elapsedTicks / Stopwatch.Frequency;
        // 締め切りの値は記録しない (processingTicks: 0)。最大処理時間の欄は、1 ブロックの値のまま残すため。
        if (elapsed > (double)frames / sampleRate) Diagnostics?.Record(AudioDiagnosticKind.ProcessingOverrun);
    }
}
