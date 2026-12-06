#requires -Version 7.0
<#
.SYNOPSIS
    重新產生 OpenCC 封裝的黃金樣本：語料與官方命令列工具對它的 s2tw、s2twp 輸出。

.DESCRIPTION
    1. 以 make-corpus.mjs（固定的亂數種子，結果可重現）重新產生語料 corpus.txt 與每行的類別、來源 corpus-meta.tsv。
       語料的一部分取自 OpenCC 原始碼中的測試案例與美國憲法譯文，因此需要 fetch-sources.ps1 取得的原始碼。
    2. 以官方發行頁的 Windows 可攜包（fetch-sources.ps1 已核對 SHA-256 與 Authenticode 簽章）的 opencc.exe 與
       share\opencc\s2tw.json、s2twp.json 轉換語料，去掉 CR 後寫成 expected-s2tw.txt、expected-s2twp.txt。

    輸出到 tests/MailDesk.Infrastructure.Tests/Conversion/Golden。黃金樣本是「與官方命令列工具一致」的基準，
    不代表每一句都是正確的台灣用語。

.EXAMPLE
    $root = "$env:TEMP\maildesk-opencc"
    pwsh tools/opencc/make-golden.ps1 -SourceDir $root\src\opencc -PortableDir $root\x-portable
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $SourceDir,
    [Parameter(Mandatory)] [string] $PortableDir
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
$goldenDir = Join-Path $repoRoot 'tests\MailDesk.Infrastructure.Tests\Conversion\Golden'
$SourceDir = (Resolve-Path $SourceDir).Path
$PortableDir = (Resolve-Path $PortableDir).Path
New-Item -ItemType Directory -Force $goldenDir | Out-Null

node (Join-Path $PSScriptRoot 'make-corpus.mjs') $SourceDir $goldenDir
if ($LASTEXITCODE -ne 0) { throw "make-corpus.mjs exited with code $LASTEXITCODE" }

$cli = Join-Path $PortableDir 'bin\opencc.exe'
$signature = Get-AuthenticodeSignature $cli
if ($signature.Status -ne 'Valid') { throw "The Authenticode signature of $cli is $($signature.Status)" }

$scratch = Join-Path ([IO.Path]::GetTempPath()) ("maildesk-golden-" + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory $scratch | Out-Null
try {
    foreach ($config in 's2tw', 's2twp') {
        $raw = Join-Path $scratch "$config.txt"
        & $cli -c (Join-Path $PortableDir "share\opencc\$config.json") -i (Join-Path $goldenDir 'corpus.txt') -o $raw
        if ($LASTEXITCODE -ne 0) { throw "opencc.exe exited with code $LASTEXITCODE for $config" }
        $text = [IO.File]::ReadAllText($raw) -replace "`r", ''
        [IO.File]::WriteAllText((Join-Path $goldenDir "expected-$config.txt"), $text, [Text.UTF8Encoding]::new($false))
        '{0}: {1:N0} lines' -f $config, ($text.Split("`n").Count - 1)
    }
}
finally {
    Remove-Item -Recurse -Force $scratch -ErrorAction SilentlyContinue
}
