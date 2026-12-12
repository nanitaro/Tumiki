// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using Tumiki.Audio.Engine;
using Tumiki.Plugins.Control;

namespace Tumiki.Plugins;

/// <summary>プラグインのエディタ。VST3 (IPlugView) と VST2 (effEditOpen) の違いを隠して、同じ窓で扱えるようにする。</summary>
public interface IPluginEditor : IDisposable
{
    /// <summary>今の大きさ (画面のピクセル)。</summary>
    (int Width, int Height) GetSize();

    /// <summary>利用者が窓の大きさを変えてよいか。</summary>
    bool CanResize { get; }

    /// <summary>親のウィンドウに載せる。scale は画面の DPI の倍率 (96 DPI で 1.0)。</summary>
    void Attach(nint parentWindow, float scale);

    /// <summary>親のウィンドウを壊す前に外す。何度呼んでもよい。</summary>
    void Detach();

    void SetSize(int width, int height);

    /// <summary>プラグインが受け入れられる大きさに直す。</summary>
    (int Width, int Height) ConstrainSize(int width, int height);

    void SetScale(float scale);

    /// <summary>画面スレッドから定期的に呼ぶ (VST2 のエディタを動かし続けるため)。</summary>
    void Idle();

    /// <summary>プラグインが、窓の大きさを変えるよう求めてきた (幅, 高さ。画面のピクセル)。</summary>
    event Action<int, int>? Resized;
}

/// <summary>
/// エディタを、本体のプロセスの中ではなく、別プロセス (ブリッジ) の窓として開くノード。本体は窓の持ち主 (親) を教えるだけで、
/// 窓そのものはブリッジが作る。
/// </summary>
public interface IRemoteEditorNode
{
    /// <summary>
    /// エディタの窓を開く (すでに開いていれば前に出す)。ownerWindow は本体の窓のハンドル (窓の親にする)。
    /// scaleMode は、前に選んだ表示スケール (EditorScale の値。null なら自動)。showPrograms は、前に選んだプログラムの選択欄の表示
    /// (null なら選んでいない)。開けなかった理由があれば返す。
    /// </summary>
    string? OpenEditorWindow(nint ownerWindow, string? scaleMode = null, bool? showPrograms = null);

    /// <summary>利用者がエディタの窓で表示スケールを変えた (EditorScale の値。任意のスレッドから)。</summary>
    event Action<string>? EditorScaleChanged;

    /// <summary>利用者がエディタの窓で、プログラムの選択欄を出した・隠した (任意のスレッドから)。</summary>
    event Action<bool>? ProgramStripChanged;

    void CloseEditorWindow();

    bool IsEditorWindowOpen { get; }

    /// <summary>利用者がエディタの窓を閉じた (任意のスレッドから)。</summary>
    event EventHandler? EditorWindowClosed;
}

/// <summary>画面から扱うプラグインのノード (VST3 / VST2 / CLAP / DirectX / LV2 共通)。</summary>
public interface IPluginNode : IAudioNode, IProgramTarget
{
    /// <summary>プログラムチェンジの状態、MIDI ラーン、オーディオスレッドの外での作業 (画面から扱う窓口)。</summary>
    IPluginControl ControlSurface { get; }

    /// <summary>MIDI ラーンで選べるパラメータ。</summary>
    IReadOnlyList<PluginParameterInfo> GetParameters();

    /// <summary>パラメータの一覧と、いまの値 (エディタのないプラグインを、一覧から操作する用)。</summary>
    IReadOnlyList<ParameterValue> GetParameterValues();

    /// <summary>パラメータの値 (0〜1) を設定する。key は GetParameters / GetParameterValues の Key。</summary>
    void SetParameterValue(string key, double value);

    /// <summary>チャンネル (0〜15) の index 番のプログラムの名前。わからなければ null。</summary>
    string? ProgramName(int channel, int index);

    /// <summary>プラグインが今選んでいる、チャンネル (0〜15) のプログラムの番号。わからなければ -1。</summary>
    int CurrentProgram(int channel);

    /// <summary>チャンネル (0〜15) のプログラムを、何で切り替えるか (画面に出す説明)。</summary>
    string ProgramSource(int channel);

    /// <summary>エディタ窓の選択欄に出す、プログラム (内蔵プリセット) の名前の一覧 (チャンネル 1 の分)。選べなければ空。画面スレッドから呼ぶ。</summary>
    IReadOnlyList<string> GetProgramNames();

    /// <summary>プログラムを index 番 (GetProgramNames の番号) に切り替える。画面スレッドから呼ぶ。</summary>
    void SelectProgram(int index);

    /// <summary>
    /// プログラムが、プラグイン全体のプリセットか。マルチティンバーの音源 (S-MU2000 など) では、プログラムはパートごとの音色なので false
    /// (エディタ窓の選択欄はパート 1 しか変えられず、意味がないため出さない)。
    /// </summary>
    bool ProgramsArePresets => true;

    /// <summary>今の状態のバイト列 (プログラムマップに割り当てる用)。読み込めていなければ null。</summary>
    byte[]? SaveState();

    string Name { get; }

    string FilePath { get; }

    bool IsLoaded { get; }

    bool IsInstrument { get; }

    /// <summary>読み込めなかった理由。読み込めていれば null。</summary>
    string? Error { get; }

    /// <summary>状態の復元に失敗したときの警告。</summary>
    string? StateWarning { get; }

    int LatencySamples { get; }

    /// <summary>プラグインを作り直したため、エディタなどが持っていた参照が無効になった。</summary>
    event EventHandler? Reloaded;

    /// <summary>プラグインが自分のエディタ画面を持っているか。読み込めていなければ false。ノードを作ったスレッドから呼ぶ。</summary>
    bool HasEditor { get; }

    /// <summary>
    /// エディタに表示の倍率を伝えられるか (表示スケールに 100%〜200% を出すか)。既定は形式で決まる (<see cref="EditorScale.CanSendScale"/>)。
    /// LV2 は、画面が ui:scaleFactor を受け取ると宣言しているときだけ (宣言のない画面には、伝えても効かない)。
    /// </summary>
    bool CanSendEditorScale => EditorScale.CanSendScale(Format);

    /// <summary>エディタを作る (画面スレッド)。持っていない・読み込めていない・すでに開いているときは null。</summary>
    IPluginEditor? CreateEditor();

    void ReleaseEditor(IPluginEditor editor);

    /// <summary>ファイルの選択ダイアログ用の絞り込み (例: "VST3 プリセット (*.vstpreset)|*.vstpreset")。</summary>
    string PresetFilter { get; }

    string PresetExtension { get; }

    void SavePreset(string path);

    void LoadPreset(string path);
}
