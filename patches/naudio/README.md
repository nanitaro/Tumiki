# NAudio への拡張パッチ

`0001-vst3-tumiki-extensions.patch` は、`external/NAudio` (v3.3.0) に Tumiki 用の拡張を加える差分です。変更したファイルは、差分ファイルの `diff --git` の行で確かめられます。主な中身は次のとおりです。

- `NAudio.Vst3`: Realtime / チャンネル数の設定、サンプル位置付きのイベント、MIDI 出力、MIDI エフェクト、補助バス、複数のイベント入力バス、`Reset()`、`EnqueueSysEx`、`ProcessPlanar` など
- `NAudio.WinMM` の `MidiIn`: SysEx 受信バッファの本数と大きさの設定
- `NAudio.Wasapi`: `WasapiRecorder` / `WasapiPlayer` の排他・イベント駆動の扱い、`MediaFoundationReader.GetSourceAudioFormat`
- `NAudio.Dmo` の `DirectSoundOut`: 再生開始時の補充の修正
- `NAudio.SoundFile`: ビットレートの方式、`WritePcm32`、Fs 付きの `IsFormatSupported` など
- `NAudio.Midi` の `MidiFile`: ノートオフとノートオンの対応づけの高速化
- `NAudio.Sampler`: 音源データを再読み込みせず、発音・残響・チャンネル・RPN・SFZ の演奏状態を初期化する `SamplerEngine.Reset`
- `NAudio.Sampler` の `SoundFontSampler`: チャンネル別の通常音色 / ドラム指定 (`SetChannelPercussion` / `GetChannelPercussion`)。SysEx の解析は Tumiki 側で行う

clone したあとは `tools\Apply-NAudioPatch.ps1` で当て、フォークを直したら `tools\Update-NAudioPatch.ps1` で作り直します。ライセンスの表示は `THIRD-PARTY-NOTICES.txt` を参照してください。

## ライセンス

- 上流の NAudio は MIT (Copyright 2008-2026 Mark Heath、`licenses/NAudio.txt`)。この表示は変えません。
- この差分で加えた変更部分は、上流と同じ **MIT** で提供します (Copyright (C) 2026 nanitaro、`licenses/NAudio-Tumiki-extensions.txt`)。
- Tumiki の本体の自作部分も MIT (Copyright (C) 2026 nanitaro、`LICENSE`) です。NAudio 部分の著作権表示は、本体とは別にそれぞれ残ります。
- 差分ファイルは `tools\Update-NAudioPatch.ps1` が作り直すので、ライセンスの表記は差分の中ではなく、このファイルに書きます。
