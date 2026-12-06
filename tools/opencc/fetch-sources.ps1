#requires -Version 7.0
<#
.SYNOPSIS
    下載釘選版本的 OpenCC 原始碼與官方 Windows 可攜包，核對 commit、SHA-256 與 Authenticode 簽章。

.DESCRIPTION
    版本、commit 與可攜包的雜湊寫在同目錄的 opencc-pin.json。下載物一律視為不可信資料：
    每一份放在 -WorkRoot 底下自己的空目錄（已存在時先刪除再建立），本指令稿只解壓與讀取，
    不在其中執行任何指令稿。-WorkRoot 應該是存放庫以外的暫存目錄。

      <WorkRoot>\src\opencc     git clone --depth 1 --branch <tag>，核對 HEAD 是釘選的 commit
      <WorkRoot>\dl-portable    官方可攜包的 zip，核對 SHA-256
      <WorkRoot>\x-portable     可攜包解壓後的內容，核對 bin\opencc.exe 的 Authenticode 簽章有效

    官方可攜包提供兩樣東西：黃金樣本的命令列工具（make-golden.ps1），以及建置時逐位元組比對字典用的官方 .ocd2。

.EXAMPLE
    pwsh tools/opencc/fetch-sources.ps1 -WorkRoot $env:TEMP\maildesk-opencc
#>
[CmdletBinding()]
param([Parameter(Mandatory)] [string] $WorkRoot)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
Add-Type -AssemblyName System.IO.Compression.FileSystem

$pin = Get-Content -Raw (Join-Path $PSScriptRoot 'opencc-pin.json') | ConvertFrom-Json

function New-EmptyDirectory([string] $Path) {
    Remove-Item -Recurse -Force $Path -ErrorAction SilentlyContinue
    New-Item -ItemType Directory -Force $Path | Out-Null
}

New-Item -ItemType Directory -Force $WorkRoot | Out-Null
$WorkRoot = (Resolve-Path $WorkRoot).Path

# 1. 原始碼
$srcRoot = Join-Path $WorkRoot 'src'
New-EmptyDirectory $srcRoot
$source = Join-Path $srcRoot 'opencc'
git -c advice.detachedHead=false clone --quiet --depth 1 --branch $pin.tag $pin.repository $source
if ($LASTEXITCODE -ne 0) { throw "git clone failed with exit code $LASTEXITCODE" }
$head = (git -C $source rev-parse HEAD).Trim()
if ($head -ne $pin.commit) { throw "Tag $($pin.tag) points to $head, expected the pinned commit $($pin.commit)" }
"OpenCC $($pin.tag) @ $head"

# 2. 官方可攜包
$download = Join-Path $WorkRoot 'dl-portable'
New-EmptyDirectory $download
$zip = Join-Path $download $pin.portable.name
Invoke-WebRequest -Uri $pin.portable.url -OutFile $zip
$hash = (Get-FileHash -Algorithm SHA256 $zip).Hash.ToLowerInvariant()
if ($hash -ne $pin.portable.sha256) { throw "$($pin.portable.name) has SHA-256 $hash, expected $($pin.portable.sha256)" }
'{0}  {1:N0} bytes  sha256 {2}' -f $pin.portable.name, (Get-Item $zip).Length, $hash

$portable = Join-Path $WorkRoot 'x-portable'
New-EmptyDirectory $portable
[IO.Compression.ZipFile]::ExtractToDirectory($zip, $portable)
$cli = Join-Path $portable 'bin\opencc.exe'
$signature = Get-AuthenticodeSignature $cli
if ($signature.Status -ne 'Valid') { throw "The Authenticode signature of $cli is $($signature.Status): $($signature.StatusMessage)" }
"opencc.exe signature: $($signature.Status), signer $($signature.SignerCertificate.Subject)"
