# SPDX-License-Identifier: MIT
# Copyright (C) 2026 nanitaro

# ビルド用。アプリと同じ ClientGuid を埋め込み、ソース不要の配布用スクリプトを生成する。
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][string]$SourcePath,
    [Parameter(Mandatory = $true)][string]$TemplatePath,
    [Parameter(Mandatory = $true)][string]$OutputPath
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$source = Get-Content -LiteralPath $SourcePath -Raw -Encoding UTF8
$pattern = '(?m)^\s*public static readonly Guid (\w+) = new\("([0-9a-fA-F-]{36})"\);\s*$'
$definitions = @([regex]::Matches($source, $pattern))
$declarationCount = [regex]::Matches($source, '(?m)^\s*public static readonly Guid\b').Count
if ($definitions.Count -eq 0 -or $definitions.Count -ne $declarationCount) {
    throw "ClientGuid の定義をすべて読み取れません: $SourcePath"
}
$guids = @($definitions | ForEach-Object { [guid]::Parse($_.Groups[2].Value) })
if ($guids -contains [guid]::Empty -or @($guids | Sort-Object -Unique).Count -ne $guids.Count) {
    throw "ClientGuid が空、または重複しています: $SourcePath"
}

$template = Get-Content -LiteralPath $TemplatePath -Raw -Encoding UTF8
$marker = '# @CLIENT_GUIDS@'
if ([regex]::Matches($template, [regex]::Escape($marker)).Count -ne 1) {
    throw "GUID の埋め込み位置を特定できません: $TemplatePath"
}
$rows = @($definitions | ForEach-Object {
    "[pscustomobject]@{ Name = '$($_.Groups[1].Value)'; ClientGuid = '$($_.Groups[2].Value)' }"
})
$generated = $template.Replace($marker, ($rows -join "`r`n    "))
$outputFile = [IO.Path]::GetFullPath($OutputPath)
# 内容が同じなら更新日時を維持し、不要な再コピーを避ける。
if (-not [IO.File]::Exists($outputFile) -or [IO.File]::ReadAllText($outputFile) -cne $generated) {
    [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($outputFile)) | Out-Null
    # Windows PowerShell 5.1 が日本語を読み取れるよう UTF-8 BOM を付ける。
    [IO.File]::WriteAllText($outputFile, $generated, [Text.UTF8Encoding]::new($true))
}
