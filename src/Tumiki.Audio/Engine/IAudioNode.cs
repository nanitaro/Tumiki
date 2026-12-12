// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Text.Json.Nodes;
using Tumiki.Core.Graph;

namespace Tumiki.Audio.Engine;

/// <summary>エンジンの処理形式。</summary>
public readonly record struct EngineFormat(int SampleRate, int MaxFrames);

/// <summary>グラフのノードの実体。Process はオーディオスレッドから呼ばれる。</summary>
public interface IAudioNode : IDisposable
{
    /// <summary>ポートの一覧。順番は ProcessContext の配列の順番と同じ (種類と向きごと)。</summary>
    IReadOnlyList<PortInfo> Ports { get; }

    /// <summary>バイパスを許可する種類か。入出力の組の有無はモデル側でも判定する。</summary>
    bool SupportsBypass => true;

    /// <summary>処理を始める前に、画面スレッドから呼ばれる。</summary>
    void Prepare(EngineFormat format);

    void Process(ProcessContext context);

    /// <summary>
    /// 設定をそのまま反映できれば反映して true を返す。ポートが変わるなど反映できなければ false を返し、
    /// その場合は新しい設定でノードを作り直す。
    /// </summary>
    bool TryApplySettings(JsonObject settings) => false;
}

/// <summary>入力から出力までに遅延 (サンプル数) があるノード。実行プランが並列の経路との遅れをそろえる (PDC)。</summary>
public interface ILatencyNode : IAudioNode
{
    int LatencySamples { get; }

    /// <summary>遅延が変わった。任意のスレッドから呼ばれることがある。</summary>
    event EventHandler? LatencyChanged;
}

/// <summary>
/// どのポートに接続がつながっているかを知りたいノード。例えばプラグインのサイドチェイン入力は、つながっているときだけ有効にする
/// (有効なのに無音の入力は、「外部のキー信号が無音」と受け取るエフェクトがあるため)。グラフが変わるたびに、画面スレッドから呼ばれる。
/// </summary>
public interface IConnectionAwareNode : IAudioNode
{
    /// <param name="connectedInputPorts">接続がつながっている入力ポートの ID。</param>
    /// <param name="connectedOutputPorts">接続がつながっている出力ポートの ID。</param>
    void OnConnectionsChanged(IReadOnlySet<string> connectedInputPorts, IReadOnlySet<string> connectedOutputPorts);
}

/// <summary>
/// エンジンが止まったことを知りたいノード。止めたあとに届くノートオフは受け取れないので、音源のプラグインは、
/// 鳴っていた声を持ったまま止まる。何もしないと、再開したときに、その声が鳴り続ける。ここで声や残響を消す。
/// </summary>
public interface IEngineStopAwareNode : IAudioNode
{
    /// <summary>エンジンが止まった (画面スレッドから、デバイスを閉じて、オーディオスレッドが止まったあとに呼ばれる)。</summary>
    void OnEngineStopped();
}

/// <summary>
/// パニック (鳴っている音をすべて止める) に応じるノード。エンジンが動いたままでも呼ばれるので、オーディオスレッドの処理と
/// ぶつからないようにする (プラグインは RunSuspended を通す)。<see cref="IEngineStopAwareNode"/> と分けているのは、
/// 録音ノードのように、止まったときの処理 (テイクを閉じる) を動作中にしてはいけないノードがあるため。
/// </summary>
public interface IPanicAwareNode : IAudioNode
{
    /// <summary>鳴っている声と残響を消す (画面スレッドから)。</summary>
    void Panic();
}

/// <summary>
/// 大きなデータ (サンプル、ファイルの中身、長いリング) を持つノードの印。捨てたあと、配列は回収されても、ランタイムが
/// OS へメモリをすぐに返さないので、タスクマネージャーの数字が下がらない。捨てたら <see cref="AudioEngine.ReclaimMemoryIfRequested"/> で返させる。
/// </summary>
public interface ILargeMemoryNode : IAudioNode { }

/// <summary>プラグインの状態など、保存するときに設定へ書き出す必要があるノード。</summary>
public interface IStatefulNode : IAudioNode
{
    /// <summary>現在の状態を settings に書き出す (画面スレッドから呼ばれる)。</summary>
    void CaptureState(JsonObject settings);
}

/// <summary>ノードに渡す 1 ブロック分の入出力。</summary>配列はノードの Ports の順 (種類と向きごと) に並ぶ。</summary>
public sealed class ProcessContext
{
    public ProcessContext(int audioInputs, int audioOutputs, int midiInputs, int midiOutputs, int maxFrames)
    {
        AudioInputs = Enumerable.Range(0, audioInputs).Select(_ => new float[maxFrames]).ToArray();
        AudioOutputs = Enumerable.Range(0, audioOutputs).Select(_ => new float[maxFrames]).ToArray();
        MidiInputs = Enumerable.Range(0, midiInputs).Select(_ => new MidiBuffer()).ToArray();
        MidiOutputs = Enumerable.Range(0, midiOutputs).Select(_ => new MidiBuffer()).ToArray();
    }

    public int Frames { get; internal set; }

    public int SampleRate { get; internal set; }

    /// <summary>このブロックの先頭での、テンポと再生の状態。</summary>
    public TransportState Transport { get; internal set; } = TransportState.Default;

    public float[][] AudioInputs { get; }

    public float[][] AudioOutputs { get; }

    public MidiBuffer[] MidiInputs { get; }

    public MidiBuffer[] MidiOutputs { get; }

    public Span<float> Input(int index) => AudioInputs[index].AsSpan(0, Frames);

    public Span<float> Output(int index) => AudioOutputs[index].AsSpan(0, Frames);
}
