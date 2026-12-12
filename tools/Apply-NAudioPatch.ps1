# patches/naudio/ のフォークの差分を、external/NAudio (submodule、本家 v3.3.0) に当てる。
# clone したあと、`git submodule update --init` のあと、ビルドの前に 1 回実行する。
# すでに当たっていれば何もしない。何度実行しても安全。
#
# 使い方:  powershell -File tools\Apply-NAudioPatch.ps1
#          powershell -File tools\Apply-NAudioPatch.ps1 -Verify   (当たっているか調べるだけ。何も変えない)

param([switch]$Verify)

$ErrorActionPreference = 'Stop'

$root = Split-Path $PSScriptRoot -Parent
if ([string]::IsNullOrWhiteSpace($root) -or -not (Test-Path (Join-Path $root 'Tumiki.slnx'))) {
    throw "Tumiki のルートフォルダを特定できません: '$root'"
}

$sub = Join-Path $root 'external\NAudio'
$patch = Join-Path $root 'patches\naudio\0001-vst3-tumiki-extensions.patch'

if (-not (Test-Path (Join-Path $sub 'src\NAudio.Vst3'))) {
    throw "submodule が取得されていません: git submodule update --init external/NAudio"
}
if (-not (Test-Path $patch)) { throw "パッチが見つかりません: $patch" }

# git の警告 (改行コードの変換など) をエラーとして扱わず、終了コードだけで判断する
$ErrorActionPreference = 'Continue'

git -C $sub apply --reverse --check "$patch" 2>&1 | Out-Null
if ($LASTEXITCODE -eq 0) {
    Write-Host "フォークの変更は、すでに当たっています。"
    return
}
if ($Verify) {
    Write-Host "フォークの変更は、まだ当たっていません。tools\Apply-NAudioPatch.ps1 を実行してください。"
    exit 1
}

git -C $sub apply --check "$patch" 2>&1 | Out-Null
if ($LASTEXITCODE -ne 0) {
    Write-Host "パッチを当てられません。external/NAudio が、本家の v3.3.0 のままではないか、別の変更が入っています。"
    Write-Host "確認: git -C external/NAudio status    (v3.3.0 に戻すには: git -C external/NAudio checkout v3.3.0 -- .)"
    exit 1
}

git -C $sub apply "$patch" 2>&1 | Out-Null
if ($LASTEXITCODE -ne 0) { Write-Host "パッチの適用に失敗しました。"; exit 1 }
Write-Host "フォークの変更を当てました: $patch"
