#requires -Version 7.0
<#
.SYNOPSIS
    安裝程式的完整驗證：安裝 → 啟動 → 解除安裝 → 註冊全部移除、設定檔目錄保留。
.DESCRIPTION
    這個指令稿會真的在這台電腦上安裝與解除安裝 MailDesk：它會建立開始功能表的捷徑、
    寫入解除安裝的登錄項目，並在 %LOCALAPPDATA%\MailDesk.App 留下安裝根目錄。

    **只在乾淨的環境（虛擬機或測試帳戶），或使用者在場並同意時執行。**
    平常的開發驗證請用 scripts/Test-PortableUpdate.ps1，它只在暫存目錄中操作可攜版。

    驗證的重點是 ADR-0022 的兩個承諾：
      1. 解除安裝移除 MailDesk 在這位使用者的系統中所做的全部註冊（預設郵件程式、開機啟動、通知的應用程式識別），
         以及安裝根目錄與開始功能表的捷徑。
      2. 解除安裝不碰設定檔目錄 %LOCALAPPDATA%\MailDesk：郵件、草稿與待寄的郵件都還在。

    設定檔目錄預設是真正的 %LOCALAPPDATA%\MailDesk。要避免動到自己的資料，用 -ProfileDirectory 指向別處。
.EXAMPLE
    pwsh scripts/Test-SetupInstall.ps1 -Confirm
.EXAMPLE
    pwsh scripts/Test-SetupInstall.ps1 -Confirm -ProfileDirectory D:\MailDeskCheck\profile
#>
[CmdletBinding()]
param(
    # 安裝程式；預設取 artifacts/releases 中的 Setup
    [string] $Setup,

    # 驗證用的設定檔目錄；預設是產品真正的位置
    [string] $ProfileDirectory = (Join-Path $env:LOCALAPPDATA 'MailDesk'),

    # 必須明確指定才會執行；沒有它時只印出會做什麼
    [switch] $Confirm
)

$ErrorActionPreference = 'Stop'

$root = Split-Path -Parent $PSScriptRoot
$installRoot = Join-Path $env:LOCALAPPDATA 'MailDesk.App'

if (-not $Setup) {
    $Setup = (Get-ChildItem (Join-Path $root 'artifacts/releases') -Filter '*Setup.exe' -ErrorAction SilentlyContinue |
        Select-Object -First 1).FullName
}

if (-not $Confirm) {
    Write-Host @"
This script installs and uninstalls MailDesk on this computer. It creates Start Menu shortcuts,
writes an uninstall entry to the registry, and installs into:

    $installRoot

Run it only in a clean environment (a virtual machine or a test account), or with the user present
and agreeing. For everyday checks use scripts/Test-PortableUpdate.ps1 instead, which only touches a
temporary folder.

Setup package : $(if ($Setup) { $Setup } else { '(not found - run scripts/publish.ps1 first)' })
Profile       : $ProfileDirectory

Re-run with -Confirm to actually do it.
"@
    exit 2
}

if (-not $Setup -or -not (Test-Path $Setup)) {
    throw "The setup package was not found. Run scripts/publish.ps1 first, or pass -Setup."
}

$failures = [System.Collections.Generic.List[string]]::new()

function Write-Step { param([string] $Text) Write-Host ""; Write-Host "=== $Text ===" -ForegroundColor Yellow }

function Get-Registrations {
    # MailDesk 在這位使用者的系統中所做的註冊；解除安裝之後每一項都應該不存在
    [pscustomobject]@{
        MailClient   = Test-Path 'HKCU:\Software\Clients\Mail\MailDesk'
        MailtoClass  = Test-Path 'HKCU:\Software\Classes\MailDesk.mailto'
        Registered   = [bool](Get-ItemProperty 'HKCU:\Software\RegisteredApplications' -Name 'MailDesk' -ErrorAction SilentlyContinue)
        StartupOnLogin = [bool](Get-ItemProperty 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run' -Name 'MailDesk' -ErrorAction SilentlyContinue)
        AppUserModel = @(Get-ChildItem 'HKCU:\Software\Classes\AppUserModelId' -ErrorAction SilentlyContinue |
            Where-Object PSChildName -like '*MailDesk*' | ForEach-Object PSChildName)
        Uninstall    = @(Get-ChildItem 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall' -ErrorAction SilentlyContinue |
            Where-Object PSChildName -like '*MailDesk*' | ForEach-Object PSChildName)
        Shortcuts    = @(Get-ChildItem ([Environment]::GetFolderPath('Programs')) -Recurse -Filter '*MailDesk*' -ErrorAction SilentlyContinue |
            ForEach-Object FullName)
    }
}

Write-Step 'Before installing'
$before = Get-Registrations
$before | Format-List | Out-String | Write-Host

Write-Step 'Install'
Write-Host "Running $Setup (silent)..."
$install = Start-Process -FilePath $Setup -ArgumentList '--silent' -PassThru -Wait
if ($install.ExitCode -ne 0) { throw "Setup exited with code $($install.ExitCode)." }
if (-not (Test-Path $installRoot)) { throw "The install root was not created: $installRoot" }
Write-Host "Installed into $installRoot" -ForegroundColor Green

# 安裝根目錄與設定檔目錄必須是兩個不同的位置，否則解除安裝會刪掉使用者的郵件
if ($ProfileDirectory.TrimEnd('\').StartsWith($installRoot.TrimEnd('\'), [StringComparison]::OrdinalIgnoreCase)) {
    $failures.Add("The profile directory is inside the install root; uninstalling would delete the user's mail.")
}

Write-Step 'After installing'
$installed = Get-Registrations
$installed | Format-List | Out-String | Write-Host

# 安裝與更新的掛鉤不寫入任何系統註冊：預設郵件程式與開機啟動維持使用者的選擇
foreach ($name in 'MailClient', 'MailtoClass', 'Registered', 'StartupOnLogin') {
    if ($installed.$name -and -not $before.$name) {
        $failures.Add("Installing registered '$name', but installing must not register anything.")
    }
}
if ($installed.Uninstall.Count -eq 0) { $failures.Add('Installing did not create an uninstall entry.') }
if ($installed.Shortcuts.Count -eq 0) { $failures.Add('Installing did not create a Start Menu shortcut.') }

Write-Step 'Start once so that the profile exists'
$executable = Join-Path $installRoot 'current/MailDesk.exe'
Start-Process -FilePath $executable -ArgumentList @('--profile', $ProfileDirectory, '--background', '--unattended') -WindowStyle Hidden | Out-Null
$deadline = (Get-Date).AddSeconds(120)
while ((Get-Date) -lt $deadline -and -not (Test-Path (Join-Path $ProfileDirectory 'mail.db'))) {
    Start-Sleep -Milliseconds 500
}
if (-not (Test-Path (Join-Path $ProfileDirectory 'mail.db'))) {
    $failures.Add('The application did not create a mail database.')
}

# 留下一個記號，解除安裝之後再確認它還在
$marker = Join-Path $ProfileDirectory 'uninstall-check.txt'
Set-Content -Path $marker -Value 'this file must survive uninstalling' -Encoding utf8
$databaseHash = if (Test-Path (Join-Path $ProfileDirectory 'mail.db')) { (Get-FileHash (Join-Path $ProfileDirectory 'mail.db') -Algorithm SHA256).Hash } else { $null }

foreach ($process in (Get-Process -Name 'MailDesk' -ErrorAction SilentlyContinue)) {
    $path = try { $process.MainModule.FileName } catch { $null }
    if ($path -and $path.StartsWith($installRoot, [StringComparison]::OrdinalIgnoreCase)) {
        $process.Kill($true); $process.WaitForExit(10000) | Out-Null
    }
}

Write-Step 'Register as the default mail program and for startup, so that uninstalling has something to remove'
# 以產品自己的命令列登記；解除安裝的掛鉤必須把這些都移除
Write-Host 'Turn on "default mail program" and "start with Windows" in the settings centre now, then press Enter.'
Read-Host | Out-Null
$registered = Get-Registrations
$registered | Format-List | Out-String | Write-Host

Write-Step 'Uninstall'
$uninstaller = Join-Path $installRoot 'Update.exe'
$uninstall = Start-Process -FilePath $uninstaller -ArgumentList @('uninstall', '--silent') -PassThru -Wait
Write-Host "Uninstall exit code: $($uninstall.ExitCode)"

Write-Step 'After uninstalling'
$after = Get-Registrations
$after | Format-List | Out-String | Write-Host

foreach ($name in 'MailClient', 'MailtoClass', 'Registered', 'StartupOnLogin') {
    if ($after.$name) { $failures.Add("Uninstalling left the '$name' registration behind.") }
}
if ($after.AppUserModel.Count -gt 0) { $failures.Add("Uninstalling left an app identity behind: $($after.AppUserModel -join ', ')") }
if ($after.Uninstall.Count -gt 0) { $failures.Add('Uninstalling left its own uninstall entry behind.') }
if ($after.Shortcuts.Count -gt 0) { $failures.Add("Uninstalling left a Start Menu shortcut behind: $($after.Shortcuts -join ', ')") }
if (Test-Path $installRoot) { $failures.Add("Uninstalling left the install root behind: $installRoot") }

Write-Step 'The profile directory must be untouched'
if (-not (Test-Path $marker)) { $failures.Add('Uninstalling deleted the profile directory.') }
if ($databaseHash -and (Get-FileHash (Join-Path $ProfileDirectory 'mail.db') -Algorithm SHA256).Hash -ne $databaseHash) {
    $failures.Add('Uninstalling changed the mail database.')
}
Write-Host "Profile kept at $ProfileDirectory" -ForegroundColor Green

Write-Step 'Summary'
if ($failures.Count -eq 0) {
    Write-Host 'Installing registered nothing, uninstalling removed every registration, and the profile survived.' -ForegroundColor Green
    exit 0
}
foreach ($failure in $failures) { Write-Host "  $failure" -ForegroundColor Red }
exit 1
