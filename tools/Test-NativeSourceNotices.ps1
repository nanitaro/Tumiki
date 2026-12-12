# ビルド用ソースに、各パッチの変更通知が残っていることを確認する。
param(
    [Parameter(Mandatory = $true)][string]$WorkDir,
    [string]$PortsDir
)
$ErrorActionPreference = 'Stop'
if ([string]::IsNullOrWhiteSpace($PortsDir)) {
    $PortsDir = Join-Path (Split-Path $PSScriptRoot -Parent) 'build\native\ports'
}
foreach ($port in 'libsndfile', 'mp3lame', 'mpg123') {
    $sources = @(Get-ChildItem -LiteralPath (Join-Path $WorkDir "buildtrees\$port\src") -Directory -Filter '*.clean')
    if ($sources.Count -ne 1) { throw "$port のソースを一意に特定できません。再ビルドしてください。" }
    $targets = @(Get-ChildItem -LiteralPath (Join-Path $PortsDir $port) -File |
        Where-Object { $_.Extension -in '.patch', '.diff' } | ForEach-Object {
            Select-String -LiteralPath $_.FullName -Pattern '^\+\+\+ (?:b/|src/)([^\t\r\n]+)' |
                ForEach-Object { $_.Matches[0].Groups[1].Value }
        } | Sort-Object -Unique)
    if ($targets.Count -eq 0) { throw "$port の変更ファイルが見つかりません。" }
    # portfile が作る MSVC 用のコピーにも通知が継承されていることを確認する。
    if ($port -eq 'mp3lame') {
        $targets += @(Get-ChildItem -LiteralPath (Join-Path $sources[0].FullName 'vc_solution') -File |
            Where-Object { $_.Name -match '^x64_.*\.(sln|vcxproj)$' } |
            ForEach-Object { 'vc_solution/' + $_.Name })
    }
    foreach ($target in $targets) {
        $path = Join-Path $sources[0].FullName $target
        $header = (Get-Content -LiteralPath $path -TotalCount 10) -join "`n"
        if ($header -notmatch 'Modified by Tumiki \(nanitaro\), \d{4}-\d{2}-\d{2}:') {
            throw "変更通知・日付がありません: $port/$target"
        }
    }
    Write-Host "$port : $($targets.Count) ファイルの変更通知・日付を確認しました。"
}
