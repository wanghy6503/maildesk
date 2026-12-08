#requires -Version 7.0
<#
.SYNOPSIS
    發行 MailDesk 並封裝成安裝程式、更新套件與可攜版。
.DESCRIPTION
    先以自足式 win-x64 Release 發行到 artifacts/publish/<版本>，再以 vpk 封裝到 artifacts/releases。
    自足式發行內含 .NET、WPF 與 ASP.NET Core 的執行階段，使用者不需要另外安裝 .NET；
    瀏覽器元件使用系統的 Evergreen 執行階段，安裝程式在缺少時引導安裝。

    套件識別碼固定是 MailDesk.App，安裝根目錄因此是 %LOCALAPPDATA%\MailDesk.App，
    與設定檔目錄 %LOCALAPPDATA%\MailDesk 分開：解除安裝刪除整個安裝根目錄，不會碰到使用者資料。
.EXAMPLE
    pwsh scripts/publish.ps1
.EXAMPLE
    pwsh scripts/publish.ps1 -Version 0.2.0 -UpdateFeed https://example.com/maildesk/releases
#>
[CmdletBinding()]
param(
    # 發行的版本；預設取 Directory.Build.props 的版本
    [string] $Version,

    # 更新來源的網址或本機目錄；未提供時發行物不檢查更新，介面上也不顯示更新
    [string] $UpdateFeed,

    # 不預先編譯（ReadyToRun）：預設會預先編譯，自足式發行的冷啟動量測中可以操作的中位數早約 0.6 秒，代價是發行物多約 74 MB；
    # 只在需要比較或縮小發行物時關閉
    [switch] $NoReadyToRun,

    # 傳給 vpk 的簽章參數（signtool.exe 的參數）；未提供時不簽章
    [string] $SignParams,

    # 封裝結果的位置；預設 artifacts/releases。差異更新會參考這個目錄中既有的版本
    [string] $ReleasesDirectory,

    # 只發行、不封裝；用於檢查發行輸出
    [switch] $SkipPack
)

$ErrorActionPreference = 'Stop'

$root = Split-Path -Parent $PSScriptRoot
$project = Join-Path $root 'src/MailDesk.Desktop/MailDesk.Desktop.csproj'
$icon = Join-Path $root 'src/MailDesk.Desktop/Assets/MailDesk.ico'

function Invoke-Native {
    # 原生指令失敗時丟出例外，讓呼叫端不可能忽略非零的結束代碼
    param([string] $File, [string[]] $Arguments)
    Write-Host "> $File $($Arguments -join ' ')" -ForegroundColor Cyan
    & $File @Arguments
    if ($LASTEXITCODE -ne 0) {
        throw "'$File $($Arguments -join ' ')' exited with code $LASTEXITCODE."
    }
}

if (-not $Version) {
    # 版本集中寫在 Directory.Build.props；發行不另外維護一份
    $props = [xml](Get-Content (Join-Path $root 'Directory.Build.props') -Raw)
    $Version = $props.Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1
    if (-not $Version) {
        throw 'Directory.Build.props does not define a Version.'
    }
}

if ($UpdateFeed) {
    # 更新套件的雜湊與版本清單來自同一個來源，沒有另外的簽章：來源若是明文 http，網路上的任何人都能換掉套件。
    # 只接受 https 網址與絕對路徑的目錄（本機或分享資料夾）
    $feedUri = $null
    $isHttps = [Uri]::TryCreate($UpdateFeed, [UriKind]::Absolute, [ref] $feedUri) -and $feedUri.Scheme -eq 'https'
    $isDirectory = [IO.Path]::IsPathFullyQualified($UpdateFeed) -and -not ($UpdateFeed -match '^[A-Za-z][A-Za-z0-9+.-]+:')
    if (-not ($isHttps -or $isDirectory)) {
        throw "The update feed must be an https URL or a fully qualified directory path: $UpdateFeed"
    }
}

$publishDir = Join-Path $root "artifacts/publish/$Version"
$releasesDir = if ($ReleasesDirectory) {
    $PSCmdlet.GetUnresolvedProviderPathFromPSPath($ReleasesDirectory)
}
else {
    Join-Path $root 'artifacts/releases'
}

Write-Host ""
Write-Host "=== Publish $Version ===" -ForegroundColor Yellow

# 每次發行都從空的目錄開始：上一次留下的檔案會被一起封裝進去
if (Test-Path $publishDir) {
    Remove-Item $publishDir -Recurse -Force
}

$publishArguments = @(
    'publish', $project,
    '-c', 'Release',
    # 執行階段識別碼（win-x64）寫在桌面程式的專案檔中，不在命令列指定：命令列的值會傳給每個參考的專案，
    # 讓函式庫也以這個識別碼還原，進而改寫它們的套件鎖定檔
    '--self-contained', 'true',
    '-o', $publishDir,
    # 組件的版本要與套件的版本一致：「關於」頁顯示的是組件的版本，更新之後必須跟著改變
    "-p:Version=$Version",
    "-p:PublishReadyToRun=$((-not $NoReadyToRun.IsPresent).ToString().ToLowerInvariant())",
    # 偵錯符號不隨產品散布；vpk 預設也會排除 .pdb
    '-p:DebugType=none'
)
if ($UpdateFeed) {
    # 更新來源寫進組件的中繼資料；未指定時應用程式不檢查更新
    $publishArguments += "-p:MailDeskUpdateFeed=$UpdateFeed"
}

Push-Location $root
try {
    Invoke-Native dotnet $publishArguments
}
finally {
    Pop-Location
}

$exe = Join-Path $publishDir 'MailDesk.exe'
if (-not (Test-Path $exe)) {
    throw "The publish output has no MailDesk.exe: $publishDir"
}

Write-Host "Published to $publishDir" -ForegroundColor Green

if ($SkipPack) {
    return
}

Write-Host ""
Write-Host "=== Pack $Version ===" -ForegroundColor Yellow

New-Item -ItemType Directory -Force $releasesDir | Out-Null

$packArguments = @(
    'vpk', 'pack',
    # 安裝根目錄是 %LOCALAPPDATA%\MailDesk.App，與設定檔目錄 %LOCALAPPDATA%\MailDesk 分開
    '--packId', 'MailDesk.App',
    '--packTitle', 'MailDesk',
    '--packAuthors', 'MailDesk contributors',
    '--packVersion', $Version,
    '--packDir', $publishDir,
    '--mainExe', 'MailDesk.exe',
    '--icon', $icon,
    '--outputDir', $releasesDir,
    '--runtime', 'win-x64',
    # 閱讀區與撰寫區都要瀏覽器元件；缺少時由安裝程式引導安裝 Evergreen 執行階段
    '--framework', 'webview2'
)
if ($SignParams) {
    $packArguments += @('--signParams', $SignParams)
}
else {
    Write-Host 'No signing parameters were given: the installer and the executables are unsigned, so Windows SmartScreen warns on first run.' -ForegroundColor DarkYellow
}

Push-Location $root
try {
    Invoke-Native dotnet $packArguments
}
finally {
    Pop-Location
}

Write-Host ""
Write-Host "=== Result ===" -ForegroundColor Yellow
Get-ChildItem $releasesDir -File | Sort-Object Name | ForEach-Object {
    Write-Host ('{0,-52} {1,10:N0} bytes' -f $_.Name, $_.Length)
}
Write-Host ""
Write-Host "Packages are in $releasesDir" -ForegroundColor Green
