#requires -Version 7.0
<#
.SYNOPSIS
    在暫存目錄以可攜版完成「舊版建立資料 → 更新 → 新版開啟」，確認資料保留、移轉前有備份，過程不碰系統。
.DESCRIPTION
    整個流程只在暫存目錄中進行：不安裝、不寫入登錄、不建立開始功能表的捷徑。
    執行前後各掃描一次解除安裝的登錄位置與開始功能表，結束時比對；有任何新增就是失敗。

    新版本必須帶來一個 schema 移轉，資料庫才會在第一次以新版開啟時備份並移轉。
    為此指令稿在封裝新版之前，暫時在移轉資料夾中放一個額外的移轉指令稿，封裝完立刻移除
    （存放庫因此不留下任何變更）；這與真正的新版發布多一個移轉是同一回事。

    應用程式以 --background 啟動，不顯示任何視窗；完成檢查後結束它。
.EXAMPLE
    pwsh scripts/Test-PortableUpdate.ps1
.EXAMPLE
    pwsh scripts/Test-PortableUpdate.ps1 -Keep
#>
[CmdletBinding()]
param(
    # 舊版與新版的版本號
    [string] $OldVersion = '0.1.0',
    [string] $NewVersion = '0.1.1',

    # 結束時保留暫存目錄（用於檢查產物）
    [switch] $Keep
)

$ErrorActionPreference = 'Stop'

$root = Split-Path -Parent $PSScriptRoot
$migrationsDirectory = Join-Path $root 'src/MailDesk.Infrastructure/Storage/Migrations'

$leftover = @(Get-ChildItem $migrationsDirectory -Filter '*_portable_update_check.sql' -File)
if ($leftover.Count -gt 0) {
    # 上一次執行被強制終止、沒有走到移除的步驟：這個移轉不屬於產品，先刪掉它再重新執行，
    # 避免它被一般的建置或發行一起帶出去
    throw "A verification migration from an interrupted run is still in the product: $($leftover[0].FullName). Delete it and run again."
}

# 產品目前的資料庫版本是最後一個移轉的編號；驗證用的移轉接在它後面，產品新增移轉時不必改這份指令稿
$currentSchemaVersion = (Get-ChildItem $migrationsDirectory -Filter '*.sql' -File |
    Where-Object { $_.Name -match '^\d{4}_' } |
    ForEach-Object { [int]$_.Name.Substring(0, 4) } |
    Measure-Object -Maximum).Maximum
$nextSchemaVersion = $currentSchemaVersion + 1
$extraMigration = Join-Path $migrationsDirectory ('{0:D4}_portable_update_check.sql' -f $nextSchemaVersion)

# 額外的移轉只放在這份工作目錄中：在共用的工作目錄執行時，不要同時提交或發行
$work = Join-Path ([System.IO.Path]::GetTempPath()) ("MailDesk.PortableUpdate." + [guid]::NewGuid().ToString('N'))
$feed = Join-Path $work 'feed'
$appDirectory = Join-Path $work 'app'
$profileDirectory = Join-Path $work 'profile'

$failures = [System.Collections.Generic.List[string]]::new()

function Write-Step { param([string] $Text) Write-Host ""; Write-Host "=== $Text ===" -ForegroundColor Yellow }

function Invoke-Native {
    param([string] $File, [string[]] $Arguments)
    Write-Host "> $File $($Arguments -join ' ')" -ForegroundColor DarkGray
    & $File @Arguments | Out-Null
    if ($LASTEXITCODE -ne 0) {
        throw "'$File' exited with code $LASTEXITCODE."
    }
}

function Get-SystemFootprint {
    <#
        解除安裝的登錄項目、MailDesk 可能寫入的登錄位置，以及兩個開始功能表資料夾的內容。
        可攜版不應該動到其中任何一項。
    #>
    $uninstall = @(Get-ChildItem 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall' -ErrorAction SilentlyContinue | ForEach-Object PSChildName)
    $ourKeys = @(
        'HKCU:\Software\Clients\Mail\MailDesk',
        'HKCU:\Software\Classes\MailDesk.mailto',
        'HKCU:\Software\Classes\AppUserModelId'
    ) | Where-Object { Test-Path $_ }
    $run = @()
    if (Test-Path 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run') {
        $run = @((Get-ItemProperty 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run').PSObject.Properties |
            Where-Object { $_.Name -notlike 'PS*' } | ForEach-Object Name)
    }
    $startMenu = @(
        [Environment]::GetFolderPath('Programs'),
        [Environment]::GetFolderPath('CommonPrograms')
    ) | Where-Object { $_ -and (Test-Path $_) } | ForEach-Object {
        Get-ChildItem $_ -Recurse -File -ErrorAction SilentlyContinue | ForEach-Object FullName
    }

    return [pscustomobject]@{
        Uninstall = $uninstall | Sort-Object
        OurKeys   = $ourKeys | Sort-Object
        Run       = $run | Sort-Object
        StartMenu = @($startMenu) | Sort-Object
    }
}

function Compare-Footprint {
    param($Before, $After)
    foreach ($name in 'Uninstall', 'OurKeys', 'Run', 'StartMenu') {
        $added = @(Compare-Object -ReferenceObject @($Before.$name) -DifferenceObject @($After.$name) |
            Where-Object SideIndicator -eq '=>' | ForEach-Object InputObject)
        if ($added.Count -gt 0) {
            $failures.Add("$name gained: $($added -join ', ')")
        }
    }
}

function Invoke-Sqlite {
    <#
        以 Node 內建的 sqlite 讀寫資料庫。產品的資料庫元件只在自足式發行物中，
        不能載進這個行程；驗證只需要讀幾個值與寫一列資料。
    #>
    param([string] $Database, [string] $Script)
    $file = Join-Path $work ("sqlite." + [guid]::NewGuid().ToString('N') + ".js")
    Set-Content -Path $file -Value $Script -Encoding utf8
    $output = & node $file $Database
    if ($LASTEXITCODE -ne 0) {
        throw "The sqlite step failed: $output"
    }
    Remove-Item $file -Force
    return $output
}

function Get-DatabaseVersion {
    param([string] $Database)
    if (-not (Test-Path $Database)) { return 0 }
    $value = (Invoke-Sqlite -Database $Database -Script @'
const { DatabaseSync } = require("node:sqlite");
const db = new DatabaseSync(process.argv[2], { readOnly: true });
console.log(db.prepare("PRAGMA user_version").get().user_version);
'@) | Select-Object -Last 1
    return [int]$value
}

function Stop-MailDesk {
    # 只結束這個暫存目錄裡的執行個體，不碰使用者可能正在用的 MailDesk
    foreach ($process in (Get-Process -Name 'MailDesk' -ErrorAction SilentlyContinue)) {
        $path = try { $process.MainModule.FileName } catch { $null }
        if ($path -and $path.StartsWith($appDirectory, [StringComparison]::OrdinalIgnoreCase)) {
            $process.Kill($true)
            $process.WaitForExit(10000) | Out-Null
        }
    }
}

function Start-MailDesk {
    <#
        以背景模式啟動（不顯示視窗），等資料庫移轉到預期的版本，再結束它。
        設定檔指向暫存目錄，所以不會碰到使用者真正的資料。
        啟動的是可攜版根目錄的執行檔，它再去執行 current 之下的那一份。
    #>
    param([string] $Executable, [int] $ExpectedVersion)
    Start-Process -FilePath $Executable `
        -ArgumentList @('--profile', $profileDirectory, '--background', '--unattended') `
        -WindowStyle Hidden | Out-Null
    try {
        $database = Join-Path $profileDirectory 'mail.db'
        $deadline = (Get-Date).AddSeconds(120)
        while ((Get-Date) -lt $deadline) {
            if ((Get-DatabaseVersion $database) -ge $ExpectedVersion) {
                # 移轉與備份是同一個交易之後的事；給它一點時間把備份寫完
                Start-Sleep -Seconds 2
                return
            }
            Start-Sleep -Milliseconds 500
        }
        throw "The database did not reach version $ExpectedVersion within the time limit."
    }
    finally {
        Stop-MailDesk
    }
}

New-Item -ItemType Directory -Force $work, $feed | Out-Null
Write-Host "Work directory: $work"

$before = Get-SystemFootprint
Write-Host "Baseline: $($before.Uninstall.Count) uninstall entries, $($before.StartMenu.Count) start menu files."

try {
    Write-Step "Pack $OldVersion (the version the user already has)"
    # 更新來源是本機目錄；舊版就是從這裡找到新版的
    Invoke-Native pwsh @('-NoProfile', '-File', (Join-Path $PSScriptRoot 'publish.ps1'), '-Version', $OldVersion, '-UpdateFeed', $feed, '-ReleasesDirectory', $feed)

    Write-Step 'Install the portable build into the temporary folder'
    # 兩個版本封裝到同一個目錄，可攜版的檔名不帶版本號，所以在封裝新版之前先把舊版解開
    $portable = Join-Path $feed 'MailDesk.App-win-Portable.zip'
    if (-not (Test-Path $portable)) {
        throw "No portable package for $OldVersion was produced in $feed."
    }
    Expand-Archive -Path $portable -DestinationPath $appDirectory -Force
    $executable = Join-Path $appDirectory 'MailDesk.exe'
    if (-not (Test-Path (Join-Path $appDirectory '.portable'))) {
        $failures.Add('The portable package has no .portable marker, so it may behave as an installed build.')
    }
    Write-Host "Portable executable: $executable"

    Write-Step "Pack $NewVersion (brings one more schema migration)"
    @'
-- 只在可攜版更新的驗證中使用：由驗證指令稿暫時放進來，封裝完立刻移除。
-- 新版本帶來一個移轉，資料庫才會在第一次以新版開啟時先備份再移轉。
CREATE TABLE portable_update_check (
    id  INTEGER PRIMARY KEY CHECK (id = 1)
) STRICT;
'@ | Set-Content -Path $extraMigration -Encoding utf8
    Invoke-Native pwsh @('-NoProfile', '-File', (Join-Path $PSScriptRoot 'publish.ps1'), '-Version', $NewVersion, '-UpdateFeed', $feed, '-ReleasesDirectory', $feed)
    Remove-Item $extraMigration -Force
    Write-Host "The temporary migration was removed from the repository." -ForegroundColor DarkGray

    Write-Step "Create data with $OldVersion"
    New-Item -ItemType Directory -Force $profileDirectory | Out-Null
    Start-MailDesk -Executable $executable -ExpectedVersion $currentSchemaVersion

    $database = Join-Path $profileDirectory 'mail.db'
    Invoke-Sqlite -Database $database -Script @'
const { DatabaseSync } = require("node:sqlite");
const db = new DatabaseSync(process.argv[2]);
db.prepare("INSERT INTO saved_search (name, query_text, scope, sort_order, created_at) VALUES (?, ?, ?, ?, ?)")
  .run("verification", "from:someone@example.com", "{}", 1, Date.now());
db.close();
'@ | Out-Null
    $oldVersionNumber = (Invoke-Sqlite -Database $database -Script @'
const { DatabaseSync } = require("node:sqlite");
const db = new DatabaseSync(process.argv[2], { readOnly: true });
console.log(db.prepare("PRAGMA user_version").get().user_version);
'@) | Select-Object -Last 1
    Write-Host "Database version after $OldVersion`: $oldVersionNumber"
    Write-Host "One saved search was created."

    $backups = Join-Path $profileDirectory 'backups'
    $backupsBefore = @(if (Test-Path $backups) { Get-ChildItem $backups -File | ForEach-Object Name })

    Write-Step "Update to $NewVersion"
    <#
        應用程式下載新版之後，由可攜版自己的更新程式套用；這裡直接把更新來源目錄中的
        完整套件交給它，與應用程式按下「下載並重新啟動」之後走的是同一條路。
        --norestart：套用完不重新啟動，避免在這台電腦上跳出視窗。
    #>
    $updateExe = Join-Path $appDirectory 'Update.exe'
    if (-not (Test-Path $updateExe)) {
        throw "The portable package has no Update.exe: $appDirectory"
    }
    $newPackage = Join-Path $feed "MailDesk.App-$NewVersion-full.nupkg"
    if (-not (Test-Path $newPackage)) {
        throw "The update feed has no package for $NewVersion`: $newPackage"
    }
    & $updateExe apply --silent --norestart --package $newPackage 2>&1 | Write-Host
    if ($LASTEXITCODE -ne 0) {
        throw "Update.exe apply exited with code $LASTEXITCODE."
    }

    $fileVersion = (Get-Item (Join-Path $appDirectory 'current/MailDesk.exe')).VersionInfo.FileVersion
    Write-Host "Executable version after the update: $fileVersion"
    if (-not $fileVersion.StartsWith($NewVersion)) {
        $failures.Add("The executable is still $fileVersion after updating to $NewVersion.")
    }

    Write-Step "Open the profile with $NewVersion"
    Start-MailDesk -Executable $executable -ExpectedVersion $nextSchemaVersion

    Write-Step 'Check the result'
    $newVersionNumber = (Invoke-Sqlite -Database $database -Script @'
const { DatabaseSync } = require("node:sqlite");
const db = new DatabaseSync(process.argv[2], { readOnly: true });
const row = db.prepare("SELECT COUNT(*) AS n FROM saved_search WHERE name = 'verification'").get();
const migrated = db.prepare("SELECT COUNT(*) AS n FROM sqlite_master WHERE name = 'portable_update_check'").get();
console.log(db.prepare("PRAGMA user_version").get().user_version + "|" + row.n + "|" + migrated.n);
'@) | Select-Object -Last 1
    $parts = $newVersionNumber.Split('|')
    Write-Host "Database version: $($parts[0]); saved searches kept: $($parts[1]); new table present: $($parts[2])"

    if ([int]$parts[0] -le [int]$oldVersionNumber) { $failures.Add('The schema was not migrated by the new version.') }
    if ([int]$parts[1] -ne 1) { $failures.Add('The data created by the old version was not kept.') }
    if ([int]$parts[2] -ne 1) { $failures.Add('The migration that the new version brings was not applied.') }

    $backupsAfter = @(if (Test-Path $backups) { Get-ChildItem $backups -File | ForEach-Object Name })
    $newBackups = @(Compare-Object -ReferenceObject @($backupsBefore) -DifferenceObject @($backupsAfter) |
        Where-Object SideIndicator -eq '=>' | ForEach-Object InputObject)
    Write-Host "Backups taken before the migration: $($newBackups -join ', ')"
    if ($newBackups.Count -eq 0) { $failures.Add('No backup was taken before the migration.') }

    Write-Step 'Refuse a database that a newer version wrote (downgrade)'
    <#
        把資料庫的版本調到比應用程式支援的還新，模擬「使用者裝回舊版」。
        應用程式必須拒絕開啟、不修改資料庫，並以結束代碼 1 結束；
        --unattended 時不顯示對話框，只留下日誌。
    #>
    $downgradeProfile = Join-Path $work 'downgrade'
    New-Item -ItemType Directory -Force $downgradeProfile | Out-Null
    Copy-Item $database (Join-Path $downgradeProfile 'mail.db')
    $downgradeDatabase = Join-Path $downgradeProfile 'mail.db'
    Invoke-Sqlite -Database $downgradeDatabase -Script @'
const { DatabaseSync } = require("node:sqlite");
const db = new DatabaseSync(process.argv[2]);
db.exec("PRAGMA user_version = 999");
db.close();
'@ | Out-Null

    $hashBefore = (Get-FileHash $downgradeDatabase -Algorithm SHA256).Hash
    # 結束代碼要從應用程式本身取得：可攜版根目錄的執行檔只是啟動器，不會把子程序的結束代碼傳回來
    $downgrade = Start-Process -FilePath (Join-Path $appDirectory 'current/MailDesk.exe') `
        -ArgumentList @('--profile', $downgradeProfile, '--unattended') `
        -PassThru -Wait -WindowStyle Hidden
    $hashAfter = (Get-FileHash $downgradeDatabase -Algorithm SHA256).Hash

    Write-Host "Exit code: $($downgrade.ExitCode)"
    if ($downgrade.ExitCode -ne 1) { $failures.Add("A newer database should exit with code 1, not $($downgrade.ExitCode).") }
    if ($hashBefore -ne $hashAfter) { $failures.Add('The database was modified even though the application refused to open it.') }

    $log = Get-ChildItem (Join-Path $downgradeProfile 'logs') -Filter '*.log' -ErrorAction SilentlyContinue |
        Sort-Object LastWriteTime | Select-Object -Last 1
    if (-not $log) {
        $failures.Add('The refusal was not written to a log.')
    }
    else {
        $explained = Select-String -Path $log.FullName -Pattern 'newer|NewerVersion|mail database' -Quiet
        Write-Host "Log: $($log.Name) (explains the refusal: $explained)"
        if (-not $explained) { $failures.Add('The log does not say why the database could not be opened.') }
    }

    Write-Host 'The database was not modified.' -ForegroundColor DarkGray
}
finally {
    if (Test-Path $extraMigration) {
        Remove-Item $extraMigration -Force
        Write-Host "The temporary migration was removed from the repository." -ForegroundColor DarkGray
    }

    Write-Step 'Check that nothing on this computer changed'
    Compare-Footprint -Before $before -After (Get-SystemFootprint)

    if ($Keep) {
        Write-Host "The temporary folder was kept: $work"
    }
    elseif (Test-Path $work) {
        Remove-Item $work -Recurse -Force -ErrorAction SilentlyContinue
    }
}

Write-Step 'Summary'
if ($failures.Count -eq 0) {
    Write-Host 'The portable build updated, kept the data, migrated the schema with a backup, and touched nothing on this computer.' -ForegroundColor Green
    exit 0
}

foreach ($failure in $failures) {
    Write-Host "  $failure" -ForegroundColor Red
}
exit 1
