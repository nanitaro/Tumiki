// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

namespace Tumiki.Core.Devices;

/// <summary>NAudio が Windows で対応しているサウンド API。</summary>
public enum AudioApi
{
    WinMM,
    DirectSound,
    WasapiShared,
    WasapiExclusive,
    /// <summary>出力デバイスの音を録る (入力専用)。</summary>
    WasapiLoopback,
    Asio,
    /// <summary>
    /// 特定のアプリの音だけ (または、特定のアプリ以外の音) を録る (入力専用)。Windows 10 2004 以降。
    /// AudioDeviceRef.Id に「対象の指定」を入れる (形式は ProcessLoopbackTarget)。
    /// </summary>
    WasapiProcessLoopback,
}

public enum MidiApi
{
    WinMM,
    WinRT,
}

public enum AudioBitDepth
{
    Auto,
    Float32,
    Pcm32,
    Pcm24,
    Pcm16,
}

/// <summary>
/// ディザの方式。保存ファイルには名前で書くので、値は末尾に足す。
/// Auto は古いファイルのために残し、意味は TPDF。ノイズシェーピングは、係数のないサンプルレートでは TPDF になる (DitherCatalog)。
/// </summary>
public enum AudioDitherMode
{
    Auto,
    None,
    Tpdf,
    Rpdf,
    TpdfHighPass,
    Gaussian,
    ShapedFirstOrder,
    Lipshitz,
    FWeighted,
    ModifiedEWeighted,
    ImprovedEWeighted,
    Shibata,
    ShibataLow,
    ShibataHigh,
}

/// <summary>
/// オーディオデバイスの参照。Id は API ごとの識別子 (WinMM はデバイス名、WASAPI はエンドポイント ID など)。
/// Id で見つからなければ Name で探す。
/// </summary>
public sealed record AudioDeviceRef(AudioApi Api, string Id, string Name)
{
    public override string ToString() => $"{Api}: {Name}";
}

public sealed record MidiDeviceRef(MidiApi Api, string Id, string Name)
{
    public override string ToString() => $"{Api}: {Name}";
}

/// <summary>オーディオエンジンの設定。マスターデバイスのコールバックでグラフ全体を処理する。</summary>
public sealed record AudioSettings
{
    /// <summary>グラフ全体の処理を進める出力デバイス。null なら既定の WASAPI 共有モードの出力。</summary>
    public AudioDeviceRef? MasterDevice { get; init; }

    public int SampleRate { get; init; } = 48000;

    public AudioBitDepth BitDepth { get; init; } = AudioBitDepth.Auto;

    public AudioDitherMode Dither { get; init; } = AudioDitherMode.Auto;

    /// <summary>入力がちょうど 0 の間は、ディザをかけずにデジタルの無音を保つ。</summary>
    public bool MuteDitherOnSilence { get; init; }

    /// <summary>グラフを処理するブロックの長さ (サンプル数)。</summary>
    public int BlockSize { get; init; } = 256;

    /// <summary>WinMM / DirectSound / WASAPI で使うバッファの長さ (ミリ秒)。</summary>
    public int LatencyMilliseconds { get; init; } = 20;
}
