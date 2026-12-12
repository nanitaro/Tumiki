// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Text.Json;
using System.Text.Json.Serialization;
using Tumiki.Core.Graph;

namespace Tumiki.Bridge;

/// <summary>本体 → ブリッジへの要求。</summary>
public enum BridgeOp
{
    /// <summary>ノードを作る。応答は NodeInfo。</summary>
    Init = 1,
    Prepare,
    /// <summary>今の状態を設定として返す (プラグインの状態を含む)。</summary>
    CaptureState,
    TryApplySettings,
    SavePreset,
    LoadPreset,
    OpenEditor,
    CloseEditor,
    GetStatus,
    BeginLearn,
    CancelLearn,
    TakeLearned,
    GetParameters,
    SaveStateBytes,
    ConnectionsChanged,
    Shutdown,
    GetParameterValues,
    SetParameterValue,
    /// <summary>本体のエンジンが止まった。中のノードに、鳴っていた声を消させる。</summary>
    EngineStopped,
    /// <summary>パニック (エンジンは動いたまま)。中のノードに、鳴っている声を消させる。</summary>
    Panic,
}

/// <summary>ブリッジ → 本体への通知 (応答を待たない)。</summary>
public enum BridgeNotify
{
    LatencyChanged = 1,
    EditorClosed,
    Reloaded,
    /// <summary>利用者がエディタ窓の表示スケールを変えた。ペイロードは、UTF-8 の文字列 (EditorScale の値)。</summary>
    EditorScaleChanged,
    /// <summary>利用者がエディタ窓のプログラムの選択欄を出した・隠した。ペイロードは、"1" (出す) か "0" (隠す)。</summary>
    ProgramStripChanged,
}

/// <summary>
/// ブリッジ側のノードが作られた結果。ポートの構成と、共有メモリの大きさの前提。
/// HasEditor は、古いブリッジの応答には無いので、省略できる (そのときは、今までどおりボタンを出すよう true)。
/// CanSendEditorScale も省略できる (null なら、形式の既定)。
/// </summary>
public sealed record NodeInfoDto(
    string Name,
    bool Instrument,
    bool Loaded,
    string? Error,
    string? StateWarning,
    int Latency,
    List<PortInfo> Ports,
    int AudioInputs,
    int AudioOutputs,
    bool HasMidiOutput,
    string PresetFilter,
    string PresetExtension,
    bool HasEditor = true,
    bool? CanSendEditorScale = null);

public sealed record InitRequest(string Format, string SettingsJson, int SampleRate, string SessionId, int Capacity);

public sealed record PrepareRequest(int SampleRate, int MaxFrames);

public sealed record SettingsDto(string Json);

public sealed record PathDto(string Path);

/// <summary>
/// ScaleMode は、前に選んだ表示スケール (EditorScale の値)。ShowPrograms は、前に選んだプログラムの選択欄の表示 (null なら選んでいない)。
/// どちらも、古い本体からの要求には無いので、省略できる。
/// </summary>
public sealed record OpenEditorRequest(long OwnerWindow, string? ScaleMode = null, bool? ShowPrograms = null);

public sealed record TextDto(string? Text);

public sealed record KeyDto(string Key);

public sealed record LearnedDto(bool Learned, int Channel, int Controller);

public sealed record BytesDto(string? Base64);

public sealed record ParameterDto(string Key, string Name);

public sealed record ParameterValueDto(string Key, string Name, double Value, string Display, int Steps);

public sealed record SetParameterRequest(string Key, double Value);

public sealed record ConnectionsDto(List<string> Inputs, List<string> Outputs);

/// <summary>チャンネル 1 つ分の、プログラムチェンジの状態と、プラグインが今選んでいるプログラム。</summary>
public sealed record ChannelStatusDto(
    int Channel,
    int Msb,
    int Lsb,
    int Program,
    bool BankHandledByPlugin,
    int LastAction,
    int LastIndex,
    bool OutOfRange,
    long Changes,
    int CurrentProgram,
    string? CurrentProgramName,
    string Source,
    bool HasProgramParameter,
    int ProgramCount);

/// <summary>ノードの今の状態。画面が一定の間隔で読むので、1 回の要求にまとめてある。</summary>
public sealed record StatusDto(
    bool Loaded,
    string? Error,
    string? StateWarning,
    int Latency,
    bool Busy,
    string? ControlError,
    bool EditorOpen,
    List<ChannelStatusDto> Channels);

/// <summary>要求と応答の中身を、JSON の byte[] として組み立てる・読む。</summary>
public static class BridgeJson
{
    static readonly JsonSerializerOptions s_options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() },
    };

    public static byte[] Write<T>(T value) => JsonSerializer.SerializeToUtf8Bytes(value, s_options);

    public static T Read<T>(byte[] payload) =>
        JsonSerializer.Deserialize<T>(payload, s_options) ?? throw new InvalidDataException($"{typeof(T).Name} を読めません");

    public static readonly byte[] Empty = [];
}
