#requires -Version 7.0
<#
.SYNOPSIS
    依套件鎖定檔產生或更新 THIRD_PARTY_NOTICES.md 的元件表。
.DESCRIPTION
    元件取自五個產品專案（src 下，不含測試與工具）的套件鎖定檔，以及網頁資產的正式相依
    （src/web 的鎖定檔，只算打包進產品的，不含只用於開發與測試的）。
    版本以鎖定檔為準，授權與來源取自每個套件自己宣告的中繼資料（.nuspec 或 package.json）。

    只重新產生兩張表（隨產品散布的元件、打包進網頁資產的元件）；檔案中手寫的說明段落、
    僅用於開發與測試的元件、隨附的原生元件與移植自 Mailspring 的內容都原樣保留。
.EXAMPLE
    pwsh scripts/New-ThirdPartyNotices.ps1
.EXAMPLE
    pwsh scripts/New-ThirdPartyNotices.ps1 -Check
#>
[CmdletBinding()]
param(
    # 只檢查檔案是不是已經最新，不寫入；有差異時以結束代碼 1 結束
    [switch] $Check
)

$ErrorActionPreference = 'Stop'

$root = Split-Path -Parent $PSScriptRoot
$noticesFile = Join-Path $root 'THIRD_PARTY_NOTICES.md'
$productProjects = @('MailDesk.Core', 'MailDesk.Infrastructure', 'MailDesk.Presentation', 'MailDesk.DesignSystem', 'MailDesk.Desktop')

$packagesFolder = if ($env:NUGET_PACKAGES) { $env:NUGET_PACKAGES } else { Join-Path $HOME '.nuget/packages' }

<#
    少數套件以授權檔（而不是 SPDX 運算式）宣告授權，光看檔名說明不了是什麼授權。
    這裡記下讀過那個檔案之後認定的授權；新增項目前必須先讀過套件自己的授權檔。
#>
$licenseFromFile = @{
    'SQLite'                 = '公有領域'
    'Microsoft.Web.WebView2' = 'BSD-3-Clause'
}

function Get-ProductPackages {
    # 鎖定檔涵蓋直接與間接相依；專案參考不是第三方元件
    $packages = @{}
    foreach ($project in $productProjects) {
        $lockFile = Join-Path $root "src/$project/packages.lock.json"
        if (-not (Test-Path $lockFile)) {
            throw "The package lock file is missing: src/$project/packages.lock.json"
        }
        $lock = Get-Content $lockFile -Raw | ConvertFrom-Json
        foreach ($framework in $lock.dependencies.PSObject.Properties) {
            foreach ($entry in $framework.Value.PSObject.Properties) {
                if ($entry.Value.type -eq 'Project') { continue }
                $version = if ($entry.Value.resolved) { $entry.Value.resolved } else { $entry.Value.requested }
                $packages[$entry.Name] = $version
            }
        }
    }
    return $packages
}

function Get-PackageMetadata {
    <#
        套件自己宣告的授權與來源。授權優先用 SPDX 運算式（<license type="expression">），
        沒有時用授權檔的名稱；兩者都沒有時留待人工補上。
    #>
    param([string] $Id, [string] $Version)

    $nuspec = Join-Path $packagesFolder ("{0}/{1}/{0}.nuspec" -f $Id.ToLowerInvariant(), $Version.ToLowerInvariant())
    if (-not (Test-Path $nuspec)) {
        return [pscustomobject]@{ License = 'unknown'; Source = '' }
    }

    $xml = [xml](Get-Content $nuspec -Raw)
    $metadata = $xml.package.metadata

    $license = 'unknown'
    if ($licenseFromFile.ContainsKey($Id)) {
        $license = $licenseFromFile[$Id]
    }
    elseif ($metadata.license) {
        $license = if ($metadata.license.type -eq 'expression') { $metadata.license.'#text' } else { "見套件中的 $($metadata.license.'#text')" }
    }
    elseif ($metadata.licenseUrl) {
        $license = $metadata.licenseUrl
    }

    # 來源優先用原始碼存放庫，其次是專案網址
    $source = ''
    if ($metadata.repository -and $metadata.repository.url) { $source = $metadata.repository.url }
    elseif ($metadata.projectUrl) { $source = $metadata.projectUrl }
    $source = $source -replace '\.git$', ''

    return [pscustomobject]@{ License = $license; Source = $source }
}

function Get-WebPackages {
    <#
        網頁資產只有正式相依會被打包進產品；開發與測試用的（dev）不算。
        鎖定檔中每個套件都記錄了自己宣告的授權。
    #>
    $lockFile = Join-Path $root 'src/web/package-lock.json'
    if (-not (Test-Path $lockFile)) {
        throw 'The web asset lock file is missing: src/web/package-lock.json'
    }
    # 鎖定檔的根項目鍵是空字串（專案自己），只有雜湊表的形式讀得進來
    $lock = Get-Content $lockFile -Raw | ConvertFrom-Json -AsHashtable

    $packages = @{}
    foreach ($entry in $lock.packages.GetEnumerator()) {
        $name = $entry.Key
        if (-not $name) { continue }
        $value = $entry.Value
        if ($value.dev -or $value.devOptional) { continue }
        # 鍵是 node_modules 下的路徑；套件名稱是最後一個 node_modules 之後的部分
        $index = $name.LastIndexOf('node_modules/')
        if ($index -lt 0) { continue }
        $id = $name.Substring($index + 'node_modules/'.Length)
        $packages[$id] = [pscustomobject]@{
            Version = $value.version
            License = if ($value.license) { $value.license } else { 'unknown' }
        }
    }
    return $packages
}

function Format-Table {
    param([string[]] $Header, [object[]] $Rows)
    $lines = @()
    $lines += '| ' + ($Header -join ' | ') + ' |'
    $lines += '|' + (($Header | ForEach-Object { '------' }) -join '|') + '|'
    foreach ($row in $Rows) {
        $lines += '| ' + ($row -join ' | ') + ' |'
    }
    return $lines
}

Write-Host ""
Write-Host "=== Third-party notices ===" -ForegroundColor Yellow

$dotnet = Get-ProductPackages
Write-Host "Product packages: $($dotnet.Count)"

$dotnetRows = foreach ($id in ($dotnet.Keys | Sort-Object)) {
    $version = $dotnet[$id]
    $metadata = Get-PackageMetadata -Id $id -Version $version
    $source = if ($metadata.Source) { "<$($metadata.Source)>" } else { '' }
    , @($id, $version, $source, $metadata.License)
}

$web = Get-WebPackages
Write-Host "Web asset packages: $($web.Count)"

$webRows = foreach ($id in ($web.Keys | Sort-Object)) {
    , @($id, $web[$id].Version, "<https://www.npmjs.com/package/$id>", $web[$id].License)
}

# 兩張表各自由標題與標題後的表格組成；只換掉表格，標題與它之前的說明段落保持原樣
$text = Get-Content $noticesFile -Raw
$newline = "`n"

function Set-Section {
    param([string] $Content, [string] $Heading, [string[]] $Table)
    <#
        從標題往下找到第一個表格（以 | 開頭的連續行），整塊換成新的表格。
        標題與表格之間的說明文字保留。
    #>
    $pattern = "(?s)(" + [regex]::Escape($Heading) + ".*?)(\|[^\n]*\n)+"
    # 先確認找得到；換過之後的內容可能與原本相同（已經是最新），不能用「沒有改變」判斷找不到
    if (-not [regex]::IsMatch($Content, $pattern)) {
        throw "The section '$Heading' was not found in THIRD_PARTY_NOTICES.md."
    }

    $replacement = { param($match) $match.Groups[1].Value + ($Table -join $newline) + $newline }
    return [regex]::Replace($Content, $pattern, $replacement, 1)
}

$text = Set-Section -Content $text -Heading '## 隨產品散布的元件' -Table (Format-Table -Header '元件', '版本', '來源', '授權' -Rows $dotnetRows)
$text = Set-Section -Content $text -Heading '### 打包進網頁資產的元件' -Table (Format-Table -Header '元件', '版本', '來源', '授權' -Rows $webRows)

$current = Get-Content $noticesFile -Raw
if ($text -eq $current) {
    Write-Host "THIRD_PARTY_NOTICES.md is already up to date." -ForegroundColor Green
    exit 0
}

if ($Check) {
    Write-Host 'THIRD_PARTY_NOTICES.md is out of date. Run scripts/New-ThirdPartyNotices.ps1 to update it.' -ForegroundColor Red
    exit 1
}

# 存放庫以 LF 為行尾
[System.IO.File]::WriteAllText($noticesFile, ($text -replace "`r`n", "`n"))
Write-Host "THIRD_PARTY_NOTICES.md was updated." -ForegroundColor Green
