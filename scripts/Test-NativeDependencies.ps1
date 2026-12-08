#requires -Version 7.0
<#
.SYNOPSIS
    稽核發行輸出中的原生程式庫與它們的匯入，找出乾淨的 Windows 11 不一定有的相依。
.DESCRIPTION
    列出發行目錄中每個原生（非 .NET）的 DLL 與 EXE，以 dumpbin /dependents 讀出它們匯入的 DLL，
    再與「乾淨的 Windows 11 一定有」的清單比對。不在清單中、也沒有隨發行物一起散布的匯入就是問題：
    使用者的電腦上缺少它時，應用程式會在啟動或第一次用到那個元件時失敗。

    Visual C++ 執行階段（vcruntime140.dll、msvcp140.dll 等）不是 Windows 的一部分，
    必須隨發行物散布，或由安裝程式引導安裝。
.EXAMPLE
    pwsh scripts/Test-NativeDependencies.ps1
.EXAMPLE
    pwsh scripts/Test-NativeDependencies.ps1 -PublishDirectory artifacts/publish/0.1.0
#>
[CmdletBinding()]
param(
    # 要稽核的發行目錄；預設取 artifacts/publish 下最新的版本
    [string] $PublishDirectory,

    # 列出每個原生檔案的全部匯入，不只是有問題的
    [switch] $Detailed
)

$ErrorActionPreference = 'Stop'

$root = Split-Path -Parent $PSScriptRoot

if (-not $PublishDirectory) {
    $published = Join-Path $root 'artifacts/publish'
    if (-not (Test-Path $published)) {
        throw "No publish output found. Run scripts/publish.ps1 first."
    }
    $PublishDirectory = (Get-ChildItem $published -Directory | Sort-Object LastWriteTime | Select-Object -Last 1).FullName
}
$PublishDirectory = (Resolve-Path $PublishDirectory).Path

$dumpbin = Get-ChildItem 'C:\Program Files\Microsoft Visual Studio\2022' -Filter 'dumpbin.exe' -Recurse -ErrorAction SilentlyContinue |
    Where-Object FullName -like '*Hostx64\x64*' |
    Select-Object -First 1 -ExpandProperty FullName
if (-not $dumpbin) {
    throw 'dumpbin.exe was not found. Install the Visual Studio C++ build tools, or audit with an equivalent tool.'
}

<#
    乾淨的 Windows 11 一定有的 DLL。api-ms-win-* 與 ext-ms-win-* 是 API set，
    由系統解析到實際的實作；其餘是 System32 中的系統元件。
#>
$systemDlls = @(
    'advapi32.dll', 'bcrypt.dll', 'bcryptprimitives.dll', 'combase.dll', 'comctl32.dll', 'comdlg32.dll',
    'crypt32.dll', 'd3d11.dll', 'd3d9.dll', 'd3dcompiler_47.dll', 'dcomp.dll', 'dwmapi.dll', 'dwrite.dll',
    'dxgi.dll', 'dxva2.dll', 'gdi32.dll', 'gdiplus.dll', 'imm32.dll', 'iphlpapi.dll', 'kernel32.dll',
    'kernelbase.dll', 'mf.dll', 'mfplat.dll', 'mfreadwrite.dll', 'mmdevapi.dll', 'msimg32.dll', 'mswsock.dll',
    'ncrypt.dll', 'netapi32.dll', 'normaliz.dll', 'ntdll.dll', 'ole32.dll', 'oleaut32.dll', 'oleacc.dll',
    'opengl32.dll', 'powrprof.dll', 'propsys.dll', 'psapi.dll', 'rpcrt4.dll', 'secur32.dll', 'shcore.dll',
    'shell32.dll', 'shlwapi.dll', 'user32.dll', 'userenv.dll', 'usp10.dll', 'uxtheme.dll', 'version.dll',
    'windowscodecs.dll', 'windows.ui.dll', 'winhttp.dll', 'wininet.dll', 'winmm.dll', 'winspool.drv',
    'ws2_32.dll', 'wtsapi32.dll', 'dbghelp.dll', 'cryptbase.dll', 'cfgmgr32.dll', 'setupapi.dll',
    'ntoskrnl.exe', 'hid.dll', 'avrt.dll', 'dsound.dll', 'oleacc.dll', 'urlmon.dll', 'd2d1.dll',
    # 安全性支援提供者的用戶端，System32 的一部分；HTTP/3 的 msquic.dll 以它做 TLS
    'sspicli.dll'
)

function Test-ManagedAssembly {
    # .NET 組件的 PE 選擇性標頭中有 CLI 的資料目錄（索引 14）；原生檔案沒有
    param([string] $Path)
    try {
        $stream = [System.IO.File]::OpenRead($Path)
        try {
            $reader = [System.Reflection.PortableExecutable.PEReader]::new($stream)
            try { return $reader.HasMetadata }
            finally { $reader.Dispose() }
        }
        finally { $stream.Dispose() }
    }
    catch {
        return $false
    }
}

function Get-Dependents {
    param([string] $Path)
    $output = & $dumpbin /dependents /nologo $Path 2>&1
    if ($LASTEXITCODE -ne 0) {
        throw "dumpbin failed for $Path"
    }
    # 匯入的 DLL 在「Image has the following dependencies:」之後，每行一個名稱
    $names = @()
    $inside = $false
    foreach ($line in $output) {
        $text = "$line".Trim()
        if ($text -like '*dependencies:') { $inside = $true; continue }
        if ($inside) {
            if (-not $text) { if ($names.Count -gt 0) { break } else { continue } }
            if ($text -match '^(Summary|Image has)') { break }
            if ($text -match '^[\w.\-+]+\.(dll|exe|drv)$') { $names += $text.ToLowerInvariant() }
        }
    }
    return $names
}

Write-Host ""
Write-Host "=== Native dependency audit ===" -ForegroundColor Yellow
Write-Host "Publish directory: $PublishDirectory"

# 發行物自己帶的檔案都算「隨產品散布」，匯入它們沒有問題
$shipped = @{}
Get-ChildItem $PublishDirectory -Recurse -File -Include '*.dll', '*.exe' |
    ForEach-Object { $shipped[$_.Name.ToLowerInvariant()] = $true }

$system = @{}
$systemDlls | ForEach-Object { $system[$_] = $true }

$native = @()
foreach ($file in (Get-ChildItem $PublishDirectory -Recurse -File -Include '*.dll', '*.exe' | Sort-Object FullName)) {
    if (Test-ManagedAssembly $file.FullName) { continue }
    $native += [pscustomobject]@{
        File    = [System.IO.Path]::GetRelativePath($PublishDirectory, $file.FullName)
        Imports = (Get-Dependents $file.FullName)
    }
}

Write-Host ""
Write-Host "Native binaries: $($native.Count)" -ForegroundColor Cyan

$problems = @()
foreach ($item in $native) {
    $unknown = @($item.Imports | Where-Object { -not $system.ContainsKey($_) -and -not $shipped.ContainsKey($_) -and $_ -notlike 'api-ms-win-*' -and $_ -notlike 'ext-ms-win-*' })
    Write-Host ""
    Write-Host ("  {0}  ({1} imports)" -f $item.File, $item.Imports.Count)
    if ($Detailed) {
        $item.Imports | Sort-Object | ForEach-Object { Write-Host "      $_" -ForegroundColor DarkGray }
    }
    if ($unknown.Count -gt 0) {
        foreach ($name in $unknown) {
            Write-Host "      MISSING: $name" -ForegroundColor Red
            $problems += [pscustomobject]@{ File = $item.File; Import = $name }
        }
    }
}

Write-Host ""
Write-Host "=== Summary ===" -ForegroundColor Yellow
if ($problems.Count -eq 0) {
    Write-Host "Every native import is either a Windows 11 system DLL, an API set, or shipped with the product." -ForegroundColor Green
    exit 0
}

Write-Host "These imports are neither part of a clean Windows 11 nor shipped with the product:" -ForegroundColor Red
$problems | Group-Object Import | Sort-Object Name | ForEach-Object {
    Write-Host ("  {0,-28} needed by {1}" -f $_.Name, (($_.Group | ForEach-Object File) -join ', ')) -ForegroundColor Red
}
exit 1
