# 配布するビルドに対応するソース一式 (LGPL 2.1 第6条の「対応するソース」。Tumiki.Dither.dll と同梱 DLL の分) を zip にする。
# 本体は MIT なので必須ではないが、Tumiki.Dither のソースを含むので、本体のソースも添付する。
# GitHub の Releases に、実行ファイルの zip と一緒に、この 2 つを添付する。
#   Tumiki-<版>-source.zip          本体と submodule (NAudio の原本 + patches/naudio/、vst2sdk)
#   Tumiki-<版>-native-sources.zip  同梱 DLL のソースのアーカイブ、版を固定した vcpkg 一式、triplet、ビルドの記録
# GitHub が自動で付けるソースの zip には submodule が入らないので、それだけでは足りない。
#
# 使い方:  powershell -File tools\New-ReleaseSources.ps1 -Version 1.0.0
#          (先に tools\Build-NativeLibs.ps1 を実行しておくこと。作業フォルダは同じ既定値を使う)
#
# 作業ツリーに未コミットの変更があると止める (配布物とソースが食い違わないように)。

param(
    [Parameter(Mandatory = $true)][string]$Version,
    [string]$OutDir,
    [string]$WorkDir,
    # 未コミットの変更があっても作る (試しに作るときだけ。配布には使わない)
    [switch]$AllowDirty
)

$ErrorActionPreference = 'Stop'

$root = Split-Path $PSScriptRoot -Parent
if ([string]::IsNullOrWhiteSpace($root) -or -not (Test-Path (Join-Path $root 'Tumiki.slnx'))) {
    throw "Tumiki のルートフォルダを特定できません: '$root'"
}
if ($Version -notmatch '^[0-9A-Za-z.\-]+$') { throw "版の文字列に使えない文字があります: '$Version'" }
if ([string]::IsNullOrWhiteSpace($OutDir)) { $OutDir = Join-Path $root '.tmp\release' }
if ([string]::IsNullOrWhiteSpace($WorkDir)) { $WorkDir = Join-Path $root '.tmp\native-build' }
$OutDir = [IO.Path]::GetFullPath($OutDir)
$WorkDir = [IO.Path]::GetFullPath($WorkDir)

$manifestPath = Join-Path $root 'native\win-x64\manifest.json'
if (-not (Test-Path $manifestPath)) { throw "native\win-x64\manifest.json がありません。先に tools\Build-NativeLibs.ps1 を実行してください。" }
$manifest = Get-Content $manifestPath -Raw -Encoding UTF8 | ConvertFrom-Json

# git の警告 (改行コードの変換など) をエラーとして扱わず、終了コードだけで判断する
$ErrorActionPreference = 'Continue'
function Invoke-Checked([string]$what, [scriptblock]$block) {
    & $block
    if ($LASTEXITCODE -ne 0) { throw "$what に失敗しました (終了コード $LASTEXITCODE)" }
}

# 未コミットの変更 (submodule の作業ツリーの変更は、パッチを当てた状態なので見ない)
$dirty = git -C $root status --porcelain --ignore-submodules=dirty
if ($dirty -and -not $AllowDirty) {
    throw "未コミットの変更があります。コミットしてから実行してください (試すだけなら -AllowDirty)。`n$($dirty -join "`n")"
}
$commit = git -C $root rev-parse HEAD

$stage = Join-Path $OutDir "stage-$Version"
if (-not ([IO.Path]::GetFullPath($stage)).StartsWith($OutDir.TrimEnd('\') + '\', [StringComparison]::OrdinalIgnoreCase)) {
    throw "作業先が出力フォルダの外です: $stage"
}
if (Test-Path $stage) { Remove-Item -LiteralPath $stage -Recurse -Force }
New-Item -ItemType Directory -Force $stage | Out-Null

# ---- 本体と submodule ----
$srcName = "Tumiki-$Version-source"
$srcDir = Join-Path $stage $srcName
New-Item -ItemType Directory -Force $srcDir | Out-Null
$tar = Join-Path $stage 'part.tar'
Invoke-Checked '本体の書き出し' { git -C $root archive --format=tar -o "$tar" HEAD }
Invoke-Checked '本体の展開' { tar -x -f "$tar" -C "$srcDir" }
# submodule は、本体のコミットが指す版を、それぞれの git から書き出す (NAudio は本家 v3.3.0 のまま。拡張は patches/naudio/)
$subs = git -C $root ls-tree -r HEAD | Where-Object { $_ -match '^160000 commit ' }
foreach ($line in $subs) {
    $f = $line -split '\s+', 4
    $subCommit = $f[2]; $subPath = $f[3]
    $dest = Join-Path $srcDir $subPath
    New-Item -ItemType Directory -Force $dest | Out-Null
    Invoke-Checked "$subPath の書き出し" { git -C (Join-Path $root $subPath) archive --format=tar -o "$tar" $subCommit }
    Invoke-Checked "$subPath の展開" { tar -x -f "$tar" -C "$dest" }
}
Remove-Item -LiteralPath $tar -Force
$info = @(
    "Tumiki $Version の対応するソース",
    "",
    "本体のコミット: $commit"
)
foreach ($line in $subs) { $f = $line -split '\s+', 4; $info += "submodule $($f[3]): $($f[2])" }
$info += @(
    "",
    "ビルドの手順 (README.md の「ビルド」の、配布物を作る場合。submodule はこの zip に入っています):",
    "  powershell -File tools\Apply-NAudioPatch.ps1",
    "  dotnet restore Tumiki.slnx",
    "  dotnet publish Tumiki\Tumiki.csproj -c Release",
    "同梱の DLL (native\win-x64\) のソースとビルドの手順は、Tumiki-$Version-native-sources.zip にあります。"
)
[IO.File]::WriteAllLines((Join-Path $srcDir 'SOURCE-INFO.txt'), [string[]]$info, (New-Object System.Text.UTF8Encoding $false))

# ---- 同梱 DLL のソース ----
$natName = "Tumiki-$Version-native-sources"
$natDir = Join-Path $stage $natName
New-Item -ItemType Directory -Force (Join-Path $natDir 'archives') | Out-Null
if (@($manifest.preparedSources).Count -ne 3) {
    throw '変更通知付きソースの記録がありません。Build-NativeLibs.ps1 で再ビルドしてください。'
}
& (Join-Path $PSScriptRoot 'Test-NativeSourceNotices.ps1') -WorkDir $WorkDir
New-Item -ItemType Directory -Force (Join-Path $natDir 'prepared-sources') | Out-Null
foreach ($a in $manifest.preparedSources) {
    $p = Join-Path (Join-Path $WorkDir 'prepared-sources') $a.name
    if ((Get-FileHash -LiteralPath $p -Algorithm SHA512).Hash.ToLowerInvariant() -ne $a.sha512) {
        throw "適用後ソースがビルド時の記録と違います: $($a.name)"
    }
    Copy-Item -LiteralPath $p (Join-Path $natDir 'prepared-sources')
}
# ビルド後にパッチや portfile を変更した場合も、古い DLL と組み合わせて配布しない。
foreach ($port in $manifest.overlayPorts) {
    $portDir = Join-Path (Join-Path $root 'build\native\ports') $port.name
    $files = @(Get-ChildItem -LiteralPath $portDir -File)
    if ($files.Count -ne @($port.files).Count) { throw "port のファイル数がビルド時と違います: $($port.name)" }
    foreach ($file in $port.files) {
        if ((Get-FileHash -LiteralPath (Join-Path $portDir $file.name) -Algorithm SHA256).Hash.ToLowerInvariant() -ne $file.sha256) {
            throw "port がビルド時と違います: $($port.name)/$($file.name)"
        }
    }
}
$downloads = Join-Path $WorkDir 'downloads'
foreach ($a in $manifest.sourceArchives) {
    $p = Join-Path $downloads $a.name
    if (-not (Test-Path $p)) { throw "ソースのアーカイブがありません: $p (tools\Build-NativeLibs.ps1 を実行し直してください)" }
    $h = (Get-FileHash $p -Algorithm SHA512).Hash.ToLowerInvariant()
    if ($h -ne $a.sha512) { throw "ソースのアーカイブが記録と違います: $($a.name)" }
    Copy-Item -LiteralPath $p (Join-Path $natDir 'archives')
}
# vcpkg は、ポートの定義とパッチ、ビルドを制御するスクリプトを含むので、固定した版をまるごと入れる
$vcpkgRoot = Join-Path $WorkDir 'vcpkg'
Invoke-Checked 'vcpkg の書き出し' { git -C $vcpkgRoot archive --format=zip --prefix=vcpkg/ -o (Join-Path $natDir "vcpkg-$($manifest.vcpkgCommit).zip") $manifest.vcpkgCommit }
New-Item -ItemType Directory -Force (Join-Path $natDir 'triplets') | Out-Null
Copy-Item (Join-Path $root 'build\native\triplets\*.cmake') (Join-Path $natDir 'triplets')
# vcpkg の port を差し替えたもの (libsndfile のセキュリティの修正)。DLL はこの port で作るので、ソースの一部として入れる
Copy-Item (Join-Path $root 'build\native\ports') $natDir -Recurse
Copy-Item (Join-Path $root 'tools\Build-NativeLibs.ps1') $natDir
Copy-Item (Join-Path $root 'tools\Test-NativeSourceNotices.ps1') $natDir
Copy-Item $manifestPath $natDir
$ninfo = @(
    "Tumiki $Version に同梱した DLL (libsndfile とコーデック) の対応するソース",
    "",
    "manifest.json   ビルドに使った vcpkg のコミット、triplet、Visual Studio と MSVC の版、ポートの版、DLL と各アーカイブのハッシュ",
    "archives/       各ライブラリのソースのアーカイブ (vcpkg が取得したもの。ハッシュは manifest.json)",
    "prepared-sources/  LGPL ライブラリのパッチ適用後ソース。変更した各ファイルに変更者・変更事実・日付を記載済み",
    "vcpkg-*.zip     ビルドに使った vcpkg の一式 (ports/ にポートの定義とパッチ、scripts/ にビルドを制御するスクリプト)",
    "triplets/       ビルドの設定 (x64、DLL、動的 CRT、Release)",
    "ports/          libsndfile のセキュリティ修正と、libsndfile / LAME / mpg123 の各変更ファイルへの通知を含む port",
    "                (ports/libsndfile/tumiki-security-fixes.patch。元のコミットは、差分ファイルの先頭に書いてある)",
    "Build-NativeLibs.ps1  Tumiki がこの DLL を作るのに使ったスクリプト",
    "Test-NativeSourceNotices.ps1  適用後ソースの各変更ファイルの通知・日付を検証するスクリプト",
    "",
    "作り直すには: vcpkg の zip を展開し、archives/ の中身を vcpkg の downloads フォルダに置いてから、",
    "  vcpkg install libsndfile[core,external-libs,mpeg] --triplet x64-windows-tumiki --overlay-triplets=triplets --overlay-ports=ports",
    "を実行します (Build-NativeLibs.ps1 が行っていることと同じです)。",
    "作った DLL は、Tumiki.exe と同じフォルダの同名の DLL と置き換えられます (x64 ホストと共用)。"
)
[IO.File]::WriteAllLines((Join-Path $natDir 'SOURCE-INFO.txt'), [string[]]$ninfo, (New-Object System.Text.UTF8Encoding $false))

# ---- zip にする ----
foreach ($n in $srcName, $natName) {
    $zip = Join-Path $OutDir "$n.zip"
    if (Test-Path $zip) { Remove-Item -LiteralPath $zip -Force }
    Invoke-Checked "$n.zip の作成" { tar -a -c -f "$zip" -C "$stage" "$n" }
}
$ErrorActionPreference = 'Stop'
Remove-Item -LiteralPath $stage -Recurse -Force

Write-Host "作りました:"
foreach ($n in $srcName, $natName) {
    $zip = Join-Path $OutDir "$n.zip"
    Write-Host ("  {0}  ({1:N1} MB)" -f $zip, ((Get-Item $zip).Length / 1MB))
}
