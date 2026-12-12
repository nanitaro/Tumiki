# external/NAudio (submodule) の作業ツリーにある変更を、patches/naudio/ の差分ファイルに書き出す。
# フォークの変更を直したあとに実行する。submodule の本物のインデックスや作業ツリーには触れない
# (一時的なインデックスを使って、新しいファイルも含めた差分を作る)。
#
# 使い方:  powershell -File tools\Update-NAudioPatch.ps1

$ErrorActionPreference = 'Stop'

$root = Split-Path $PSScriptRoot -Parent
if ([string]::IsNullOrWhiteSpace($root) -or -not (Test-Path (Join-Path $root 'Tumiki.slnx'))) {
    throw "Tumiki のルートフォルダを特定できません: '$root'"
}

$sub = Join-Path $root 'external\NAudio'
$patchDir = Join-Path $root 'patches\naudio'
$patch = Join-Path $patchDir '0001-vst3-tumiki-extensions.patch'
$work = Join-Path $root '.tmp'

if (-not (Test-Path (Join-Path $sub 'src\NAudio.Vst3'))) {
    throw "submodule が取得されていません: git submodule update --init external/NAudio"
}
New-Item -ItemType Directory -Force -Path $patchDir, $work | Out-Null

# 一時的なインデックス (ワークスペースの .tmp の中) に、HEAD の内容と、今の作業ツリーの内容を載せて、差分を取る
$tmpIndex = Join-Path $work 'naudio-patch-index'
if (Test-Path $tmpIndex) { Remove-Item $tmpIndex -Force }
$env:GIT_INDEX_FILE = $tmpIndex
try {
    $ErrorActionPreference = 'Continue'   # git の警告 (改行コードの変換など) を、エラーとして扱わない
    git -C $sub read-tree HEAD
    if ($LASTEXITCODE -ne 0) { throw 'git read-tree に失敗しました' }
    git -C $sub add -A 2>&1 | Out-Null
    if ($LASTEXITCODE -ne 0) { throw 'git add に失敗しました' }
    git -C $sub diff --cached --binary --no-color --output="$patch" HEAD
    if ($LASTEXITCODE -ne 0) { throw 'git diff に失敗しました' }
}
finally {
    $ErrorActionPreference = 'Stop'
    Remove-Item Env:\GIT_INDEX_FILE -ErrorAction SilentlyContinue
    if (Test-Path $tmpIndex) { Remove-Item $tmpIndex -Force }
}

$size = (Get-Item $patch).Length
if ($size -eq 0) {
    Remove-Item $patch -Force
    Write-Host "変更がないので、パッチは作りませんでした。"
    return
}
$files = (Select-String -Path $patch -Pattern '^diff --git ' | Measure-Object).Count
Write-Host "書き出しました: $patch ($files ファイル、$size バイト)"
Write-Host "確かめるには: powershell -File tools\Apply-NAudioPatch.ps1 -Verify"
