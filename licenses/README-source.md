# ソースコードとライブラリの差し替え

[English](README-source.en.md)

## ソースの入手先

Tumiki の実行ファイルは、GitHub の Releases で、次の 2 つのソースの zip と一緒に配布しています。実行ファイルと同じリリースのページから取得できます。

| ファイル | 中身 |
|---|---|
| `Tumiki-<版>-source.zip` | Tumiki 本体のソースと submodule (NAudio の原本 v3.3.0 と、Tumiki の拡張の差分 `patches/naudio/`、vst2sdk)。`SOURCE-INFO.txt` に、本体と submodule のコミットとビルドの手順 |
| `Tumiki-<版>-native-sources.zip` | 同梱 DLL の上流ソースのアーカイブ、変更通知付きの適用後ソース (`prepared-sources/`)、ビルドに使った vcpkg 一式、triplet、差し替えた port (`ports/`。セキュリティ修正と変更通知のパッチ)、`Build-NativeLibs.ps1`、`Test-NativeSourceNotices.ps1`、`manifest.json` |

## Tumiki と SoX 由来部分

Tumiki の自作部分は Copyright (C) 2026 nanitaro、MIT ライセンスです。本文は配布物ルートの `LICENSE` に含めています。
SoX 由来の FIR 係数は、転記元と同じ LGPL-2.1-or-later のまま、本体とは別の `Tumiki.Dither.dll` に入れています (ソースは `src/Tumiki.Dither/SoxDitherFilters.cs`。元の著作権・出典・変更内容の表示を残しています)。
転記元の原文は `SoX-dither.c`、LGPL の条文は `LGPL-2.1.txt` に保存しています。

`Tumiki.Dither.dll` は `Tumiki.exe` と同じフォルダ (32bit のホストの `PluginHost_x86\` にも同じもの) にあります。`src/Tumiki.Dither/` を改変して `dotnet build -c Release` で作り直し、アプリを終了してから同じ名前で置き換えられます。強い名前は付けていません。本体は `SoxDitherFilters.Coefficients(名前, サンプルレート)` と、方式の名前の定数だけを使うので、これらを残せば中身を変えられます。

ビルドの手順は `Tumiki-<版>-source.zip` の `SOURCE-INFO.txt` と `README.md` にあります。

## libsndfile とコーデック (DLL の差し替え)

同梱の DLL (`sndfile.dll`、`FLAC.dll`、`ogg.dll`、`vorbis.dll`、`vorbisenc.dll`、`opus.dll`、`libmp3lame.dll`、`mpg123.dll`) は、`Tumiki.exe` と同じフォルダにあります (64bit のプラグインホスト `Tumiki.PluginHost.exe` も同じフォルダにあり、同じ DLL を使います。32bit のホストの `PluginHost_x86\` には入れていません)。
アプリを終了してから、この DLL を、改変したもの (x64、同じ ABI) に置き換えられます。ライブラリ同士にも依存があるので、必要な DLL をそろえてください。

DLL の版、ビルドの条件、ハッシュは、`manifest.json` にあります (配布物の `native\win-x64\manifest.json` と、`Tumiki-<版>-native-sources.zip` の中)。

libsndfile、LAME、mpg123 のパッチで変更した各ファイルには、変更者・変更した事実・日付を記載しています。`ports/<ライブラリ>/tumiki-modification-notices.patch` が通知を追加し、ビルド時に `Test-NativeSourceNotices.ps1` が確認します。LAME の MSVC 用プロジェクトの生成にも通知を引き継ぎます。LAME の port は MSVC / Windows 向けで、MSBuild が使わない `include/libmp3lame.sym` のパッチは適用しません。

`prepared-sources/` は実際にビルドした LGPL ライブラリの適用後ソースで、各アーカイブの SHA-512 は `manifest.json` の `preparedSources` に記録しています。元のソースとパッチ一式も同梱するので、通知を含めて再構成できます。配布ソースの作成時には、このハッシュと port のハッシュを検証します。

---

## 配布する人へ (リリースの手順)

実行ファイルを配布するときは、**そのビルドに対応するソース一式とビルドの資料を、同じ場所で取得できるように**します (`Tumiki.Dither.dll` と同梱 DLL の LGPL 2.1 第6条。本体の MIT では必須ではありませんが、`Tumiki.Dither` のソースの提供を兼ねて、本体のソースも添付します)。GitHub が自動で付けるソースの zip には submodule が入らないので、それだけでは足りません。

1. 変更をすべてコミットする (`New-ReleaseSources.ps1` は、未コミットの変更があると止まる)。
2. DLL の版・パッチ・ビルド設定を変えたとき: `powershell -File tools\Build-NativeLibs.ps1` を実行し、結果をコミットする。変更通知のパッチを変えた場合も再ビルドする。
3. 実行ファイルを作る: `dotnet publish Tumiki\Tumiki.csproj -c Release` の出力を `Tumiki-<版>-win-x64.zip` にまとめる。配布物は framework-dependent のため、利用者には .NET 11 Desktop Runtime (x64) のインストールが必要です。32 bit プラグインを使う場合は x86 版も必要です。
4. ソースの zip を作る: `powershell -File tools\New-ReleaseSources.ps1 -Version <版>` (出力は `.tmp\release\`)。DLL を作ったときの作業フォルダ (`.tmp\native-build\`) が残っている必要がある。消したときは、手順 2 をやり直す (同じ版の vcpkg で同じソースを取り直す)。
5. そのコミットにタグ (`v<版>`) を付けて push し、GitHub でリリースを作り、3 つの zip を添付する。
6. 実行ファイルを置いている間は、ソースの zip も消さない。
