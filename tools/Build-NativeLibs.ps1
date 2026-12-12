# 同梱する libsndfile とコーデック (FLAC、Ogg、Vorbis、Opus、LAME、mpg123) の DLL を、
# 版を固定した vcpkg でソースからビルドし、native/win-x64/ に置く。
# 配布するバイナリに正確に対応するソースを示せるよう (LGPL の義務)、NuGet の出来合いの DLL は使わない。
# build\native\ports の port で、libsndfile のセキュリティ修正と LGPL ライブラリ各変更ファイルの通知を適用する。
#
# 使い方:  powershell -File tools\Build-NativeLibs.ps1
#          powershell -File tools\Build-NativeLibs.ps1 -WorkDir D:\work\native   (作業フォルダを変える)
#
# 必要なもの: Visual Studio (C++ のデスクトップ開発)、git、ネットワーク。
# CMake などの道具とソースのアーカイブは、vcpkg が作業フォルダの downloads に取得する。
# 作業フォルダの外 (%LOCALAPPDATA%\vcpkg のバイナリキャッシュなど) には書かないようにしている。

param(
    [string]$WorkDir,
    [string]$OutDir,
    # ビルドを飛ばし、前回ビルドした結果から DLL の配置と記録だけを作り直す
    [switch]$SkipBuild
)

$ErrorActionPreference = 'Stop'

# vcpkg のリリースタグ 2026.10.16。変えたら、THIRD-PARTY-NOTICES.txt と licenses/ の版も直すこと。
$VcpkgCommit = '9eec002df1cd109f8f104cd966a763daf9751489'
$Triplet = 'x64-windows-tumiki'
$Package = 'libsndfile[core,external-libs,mpeg]'
# downloads のうち、同梱する DLL のソースのアーカイブ (vcpkg が付ける名前に合わせる)。ほかはビルドの道具
$LibraryArchivePattern = '(libsndfile|flac|ogg|vorbis|opus|lame|mpg123)'

$root = Split-Path $PSScriptRoot -Parent
if ([string]::IsNullOrWhiteSpace($root) -or -not (Test-Path (Join-Path $root 'Tumiki.slnx'))) {
    throw "Tumiki のルートフォルダを特定できません: '$root'"
}
if ([string]::IsNullOrWhiteSpace($WorkDir)) { $WorkDir = Join-Path $root '.tmp\native-build' }
if ([string]::IsNullOrWhiteSpace($OutDir)) { $OutDir = Join-Path $root 'native\win-x64' }
$WorkDir = [IO.Path]::GetFullPath($WorkDir)
$OutDir = [IO.Path]::GetFullPath($OutDir)

$vcpkgRoot = Join-Path $WorkDir 'vcpkg'
$vcpkg = Join-Path $vcpkgRoot 'vcpkg.exe'
$downloads = Join-Path $WorkDir 'downloads'
$installed = Join-Path $WorkDir 'installed'
$tripletDir = Join-Path $root 'build\native\triplets'
# セキュリティ修正・変更通知を適用する port。固定した vcpkg の port より優先される
$portsDir = Join-Path $root 'build\native\ports'

New-Item -ItemType Directory -Force $WorkDir, $downloads | Out-Null

# git の進捗表示 (標準エラー) をエラーとして扱わず、終了コードだけで判断する
$ErrorActionPreference = 'Continue'
function Invoke-Checked([string]$what, [scriptblock]$block) {
    & $block
    if ($LASTEXITCODE -ne 0) { throw "$what に失敗しました (終了コード $LASTEXITCODE)" }
}

if (-not $SkipBuild) {
if (-not (Test-Path (Join-Path $vcpkgRoot '.git'))) {
    Invoke-Checked 'vcpkg の取得' { git clone --filter=tree:0 https://github.com/microsoft/vcpkg "$vcpkgRoot" }
}
$head = git -C $vcpkgRoot rev-parse HEAD
if ($head -ne $VcpkgCommit) {
    git -C $vcpkgRoot cat-file -e "$VcpkgCommit^{commit}" 2>$null
    if ($LASTEXITCODE -ne 0) { Invoke-Checked 'vcpkg の更新' { git -C $vcpkgRoot fetch origin $VcpkgCommit } }
    Invoke-Checked 'vcpkg の切り替え' { git -C $vcpkgRoot -c advice.detachedHead=false checkout $VcpkgCommit }
}
if (-not (Test-Path $vcpkg)) {
    Invoke-Checked 'vcpkg の準備' { & (Join-Path $vcpkgRoot 'bootstrap-vcpkg.bat') -disableMetrics }
}

# 前回の結果を残すと、版を変えたときに古いものが混ざるので、毎回作り直す
foreach ($d in 'installed', 'packages', 'buildtrees') {
    $p = [IO.Path]::GetFullPath((Join-Path $WorkDir $d))
    if (-not $p.StartsWith($WorkDir.TrimEnd('\') + '\', [StringComparison]::OrdinalIgnoreCase)) {
        throw "削除先が作業フォルダの外です: $p"
    }
    if (Test-Path $p) { Remove-Item -LiteralPath $p -Recurse -Force }
}

$env:VCPKG_ROOT = $vcpkgRoot
$env:VCPKG_DOWNLOADS = $downloads
$env:VCPKG_DISABLE_METRICS = '1'
Invoke-Checked 'ビルド' {
    & $vcpkg install $Package --triplet $Triplet --overlay-triplets="$tripletDir" --overlay-ports="$portsDir" `
        --x-install-root="$installed" `
        --x-packages-root="$(Join-Path $WorkDir 'packages')" `
        --x-buildtrees-root="$(Join-Path $WorkDir 'buildtrees')" `
        --downloads-root="$downloads" `
        --binarysource=clear --classic
}
}
$ErrorActionPreference = 'Stop'
if (-not (Test-Path (Join-Path $installed "$Triplet\bin\sndfile.dll"))) {
    throw "ビルドの結果が見つかりません: $installed"
}

# SkipBuild でも、通知を付ける前の古いビルドは使わない。
& (Join-Path $PSScriptRoot 'Test-NativeSourceNotices.ps1') -WorkDir $WorkDir -PortsDir $portsDir

# 通知を含む、実際にビルドしたソースを保存する (生成した MSVC プロジェクトも含む)。
$preparedDir = Join-Path $WorkDir 'prepared-sources'
New-Item -ItemType Directory -Force $preparedDir | Out-Null
$preparedSources = @()
foreach ($port in 'libsndfile', 'mp3lame', 'mpg123') {
    $source = @(Get-ChildItem -LiteralPath (Join-Path $WorkDir "buildtrees\$port\src") -Directory -Filter '*.clean')[0]
    $name = "$port-tumiki-sources.tar.gz"
    $archive = Join-Path $preparedDir $name
    Invoke-Checked "$port の適用後ソースの保存" { tar -czf $archive -C $source.FullName . }
    $preparedSources += [ordered]@{
        name = $name
        sha512 = (Get-FileHash -LiteralPath $archive -Algorithm SHA512).Hash.ToLowerInvariant()
    }
}

$vswhere = "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer\vswhere.exe"
$vsPath = & $vswhere -latest -products * -property installationPath
$vsVersion = & $vswhere -latest -products * -property installationVersion
$vcTools = ([IO.File]::ReadAllText((Join-Path $vsPath 'VC\Auxiliary\Build\Microsoft.VCToolsVersion.default.txt'))).Trim()
$dumpbin = Join-Path $vsPath "VC\Tools\MSVC\$vcTools\bin\Hostx64\x64\dumpbin.exe"
if (-not (Test-Path $dumpbin)) { throw "dumpbin が見つかりません: $dumpbin" }

# 同梱するのは、sndfile.dll が (間接的にも) 読み込む DLL だけ。
# vcpkg は FLAC++ や out123 など、libsndfile が使わない DLL も作るが、配っても表示とソースの対象が増えるだけなので入れない
$bin = Join-Path $installed "$Triplet\bin"
$needed = New-Object 'System.Collections.Generic.List[string]'
$queue = New-Object 'System.Collections.Generic.Queue[string]'
$queue.Enqueue('sndfile.dll')
while ($queue.Count -gt 0) {
    $name = $queue.Dequeue()
    if ($needed.Contains($name)) { continue }
    $needed.Add($name)
    $deps = & $dumpbin /nologo /dependents (Join-Path $bin $name) | ForEach-Object { $_.Trim() } | Where-Object { $_ -match '^[\w.+\-]+\.dll$' }
    foreach ($d in $deps) {
        $local = Get-ChildItem -LiteralPath $bin -Filter $d -ErrorAction SilentlyContinue
        if ($local) { $queue.Enqueue($local.Name) }
    }
}

# DLL を置き換える (前の DLL は消す。置き忘れの古い DLL が混ざらないように)
New-Item -ItemType Directory -Force $OutDir | Out-Null
Get-ChildItem -LiteralPath $OutDir -Filter *.dll | Remove-Item -Force
foreach ($name in $needed) { Copy-Item (Join-Path $bin $name) $OutDir }

# 何をどう作ったかを記録する (配布のときのソースの束と、文書の版の確認に使う)

$archives = @(Get-ChildItem -LiteralPath $downloads -File | Where-Object { $_.Extension -ne '.part' } | Sort-Object Name)

$ports = @()
foreach ($dir in Get-ChildItem (Join-Path $installed 'vcpkg\info') -Filter "*_$Triplet.list") {
    $parts = $dir.BaseName -split '_'
    $ports += [ordered]@{ name = $parts[0]; version = $parts[1] }
}

$manifest = [ordered]@{
    builtOn = (Get-Date -Format 'yyyy-MM-dd')
    vcpkgRepository = 'https://github.com/microsoft/vcpkg'
    vcpkgCommit = $VcpkgCommit
    vcpkgTool = ((& $vcpkg version) | Select-Object -First 1 | ForEach-Object { ($_ -split '\s+')[-1] })
    triplet = $Triplet
    package = $Package
    visualStudio = $vsVersion
    msvcTools = $vcTools
    ports = $ports
    preparedSources = $preparedSources
    # 固定した vcpkg の port の代わりに使った port (build\native\ports)。ソースの束にも入れる
    overlayPorts = @(Get-ChildItem -LiteralPath $portsDir -Directory | Sort-Object Name | ForEach-Object {
        $port = $_
        [ordered]@{ name = $port.Name; files = @(Get-ChildItem -LiteralPath $port.FullName -File | Sort-Object Name | ForEach-Object {
            [ordered]@{ name = $_.Name; sha256 = (Get-FileHash $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant() }
        }) }
    })
    dlls = @(Get-ChildItem -LiteralPath $OutDir -Filter *.dll | Sort-Object Name | ForEach-Object {
        [ordered]@{ name = $_.Name; sha256 = (Get-FileHash $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant() }
    })
    # 同梱する DLL のソース。配布のときは、これをソースの束に入れる
    sourceArchives = @($archives | Where-Object { $_.Name -match $LibraryArchivePattern } | ForEach-Object {
        [ordered]@{ name = $_.Name; sha512 = (Get-FileHash $_.FullName -Algorithm SHA512).Hash.ToLowerInvariant() }
    })
    # vcpkg がビルドのために取得した道具 (CMake、7-Zip、meson、Python、yasm など)。DLL には入らない。記録だけ残す
    buildTools = @($archives | Where-Object { $_.Name -notmatch $LibraryArchivePattern } | ForEach-Object {
        [ordered]@{ name = $_.Name; sha512 = (Get-FileHash $_.FullName -Algorithm SHA512).Hash.ToLowerInvariant() }
    })
}
$json = $manifest | ConvertTo-Json -Depth 6
[IO.File]::WriteAllText((Join-Path $OutDir 'manifest.json'), $json, (New-Object System.Text.UTF8Encoding $false))

Write-Host "DLL を $OutDir に置きました。"
Get-ChildItem -LiteralPath $OutDir -Filter *.dll | ForEach-Object { Write-Host "  $($_.Name)" }
