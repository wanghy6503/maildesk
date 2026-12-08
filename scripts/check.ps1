#requires -Version 7.0
<#
.SYNOPSIS
    執行 MailDesk 的品質關卡並以結束代碼回報結果。
.EXAMPLE
    pwsh scripts/check.ps1
.EXAMPLE
    pwsh scripts/check.ps1 -Check Test,Web -Configuration Release -ArtifactsPath D:\out\maildesk
#>
[CmdletBinding()]
param(
    [string[]] $Check = @('Build', 'Format', 'Test'),

    [ValidateSet('Debug', 'Release')]
    [string] $Configuration = 'Debug',

    [string] $ArtifactsPath
)

$ErrorActionPreference = 'Stop'

$root = Split-Path -Parent $PSScriptRoot
$solution = Join-Path $root 'MailDesk.slnx'

# 以 pwsh -File 呼叫時，逗號分隔的清單會以單一字串傳入，因此自行拆開
$requested = $Check -split ',' | ForEach-Object Trim | Where-Object { $_ }

# 不論呼叫端列出的順序，一律依固定順序執行；-in 不分大小寫
$order = 'Build', 'Format', 'Test', 'Web', 'Integration', 'E2E', 'Perf'
$unknown = $requested | Where-Object { $_ -notin $order }
if ($unknown -or -not $requested) {
    Write-Error "Unknown scope(s): $($unknown -join ', '). Valid scopes: $($order -join ', ')." -ErrorAction Continue
    exit 1
}
$scopes = $order | Where-Object { $_ -in $requested }

# 這些測試專案需要額外環境，由各自的範圍執行，不屬於 Test
$specialSuffixes = '.Integration.Tests', '.E2E.Tests', '.WebView.Tests'

$script:buildSucceeded = $false

function Invoke-Native {
    # 原生指令失敗時丟出例外，讓呼叫端不可能忽略非零的結束代碼
    param([string] $File, [string[]] $Arguments)
    Write-Host "> $File $($Arguments -join ' ')" -ForegroundColor Cyan
    & $File @Arguments
    if ($LASTEXITCODE -ne 0) {
        throw "'$File $($Arguments -join ' ')' exited with code $LASTEXITCODE."
    }
}

function Get-TestProject {
    # 指定的測試專案不存在時視為失敗，避免要求的範圍被靜默略過
    param([string] $Name)
    $project = Join-Path $root "tests/$Name/$Name.csproj"
    if (-not (Test-Path $project)) {
        throw "Test project not found: tests/$Name/$Name.csproj"
    }
    return $project
}

function Invoke-DotnetTest {
    param([string] $Project)
    $arguments = @('test', '--project', $Project, '-c', $Configuration)
    # 同一次執行已完成建置時不再重建；單獨執行時由 dotnet test 自行建置
    if ($script:buildSucceeded) { $arguments += '--no-build' }
    Invoke-Native dotnet $arguments
}

function Invoke-Scope {
    param([string] $Name)
    switch ($Name) {
        'Build' {
            Invoke-Native dotnet @('build', $solution, '-c', $Configuration)
            $script:buildSucceeded = $true
        }
        'Format' {
            $arguments = @('format', $solution, '--verify-no-changes')
            if ($script:buildSucceeded) { $arguments += '--no-restore' }
            Invoke-Native dotnet $arguments
        }
        'Test' {
            $projects = @(Get-ChildItem (Join-Path $root 'tests') -Filter '*.Tests.csproj' -Recurse -File |
                Where-Object {
                    $projectName = $_.BaseName
                    -not ($specialSuffixes | Where-Object { $projectName.EndsWith($_) })
                } |
                Sort-Object FullName)
            if ($projects.Count -eq 0) {
                throw "No test projects found under tests/ whose name ends with .Tests (excluding $($specialSuffixes -join ', '))."
            }
            # 逐一執行全部專案，一次回報所有失敗的專案
            $failed = @()
            foreach ($project in $projects) {
                try { Invoke-DotnetTest $project.FullName }
                catch {
                    Write-Host $_.Exception.Message -ForegroundColor Red
                    $failed += $project.BaseName
                }
            }
            if ($failed.Count -gt 0) {
                throw "Failing test projects: $($failed -join ', ')"
            }
        }
        'Web' {
            $web = Join-Path $root 'src/web'
            if (-not (Test-Path (Join-Path $web 'package.json'))) {
                throw 'Web project not found: src/web/package.json'
            }
            $project = Get-TestProject 'MailDesk.WebView.Tests'
            Push-Location $web
            try {
                Invoke-Native npm @('ci')
                Invoke-Native npm @('run', 'check')
            }
            finally {
                Pop-Location
            }
            Invoke-DotnetTest $project
        }
        'Integration' {
            Invoke-DotnetTest (Get-TestProject 'MailDesk.Integration.Tests')
        }
        'E2E' {
            Invoke-DotnetTest (Get-TestProject 'MailDesk.E2E.Tests')
        }
        'Perf' {
            $project = Join-Path $root 'tools/MailDesk.PerfLab'
            if (-not (Test-Path $project)) {
                throw 'Perf project not found: tools/MailDesk.PerfLab'
            }
            # 效能量測固定用 Release；建置範圍可能是 Debug，因此不加 --no-build，交給增量建置判斷
            Invoke-Native dotnet @('run', '--project', $project, '-c', 'Release')
            # 應用程式層級的量測：啟動真正的執行檔（隔離的設定檔），冷啟動、開信、搜尋、停頓、記憶體與處理器、
            # AI 串流、初次同步與長時間執行（後兩者需要 Docker）。全部是明確執行的測試，結果寫進建置輸出的 e2e/perf。
            # 長時間執行預設三十分鐘，以 MAILDESK_PERF_ENDURANCE_MINUTES 縮短。自足式發行的比較不在這裡：
            # 以執行階段識別碼還原會改寫各專案的鎖定檔，要單獨執行並在之後還原鎖定檔
            $measurements = 'ColdStartMeasurements', 'OpenMailMeasurements', 'SearchMeasurements', 'StallMeasurements',
                'AiStreamMeasurements', 'ResourceMeasurements', 'InitialSyncMeasurements', 'EnduranceMeasurements'
            $filters = $measurements | ForEach-Object { '--filter-class', "MailDesk.E2E.Tests.Performance.$_" }
            Invoke-Native dotnet (@('test', '--project', (Get-TestProject 'MailDesk.E2E.Tests'), '-c', 'Release', '--explicit', 'only') + $filters)
        }
    }
}

$results = [System.Collections.Generic.List[object]]::new()
$originalArtifactsPath = $env:ArtifactsPath
if ($ArtifactsPath) {
    # 建置設定會讀取這個環境變數決定輸出位置；相對路徑以呼叫端的目前目錄為準，結束時還原
    $env:ArtifactsPath = $PSCmdlet.GetUnresolvedProviderPathFromPSPath($ArtifactsPath)
}
# dotnet 從目前目錄往上尋找 global.json；不在存放庫內執行時，dotnet test 會退回舊的 VSTest 模式而無法辨識參數
Push-Location $root
try {
    foreach ($scope in $scopes) {
        # 建置失敗時其餘範圍沒有可信的輸出可驗證，直接標記為略過
        if ('Build' -in $scopes -and $scope -ne 'Build' -and -not $script:buildSucceeded) {
            $results.Add([pscustomobject]@{ Scope = $scope; Result = 'skipped'; Duration = [TimeSpan]::Zero })
            continue
        }

        Write-Host ""
        Write-Host "=== $scope ===" -ForegroundColor Yellow
        $watch = [System.Diagnostics.Stopwatch]::StartNew()
        $result = 'passed'
        try {
            Invoke-Scope $scope
        }
        catch {
            Write-Host "$scope failed: $($_.Exception.Message)" -ForegroundColor Red
            $result = 'failed'
        }
        $watch.Stop()
        $results.Add([pscustomobject]@{ Scope = $scope; Result = $result; Duration = $watch.Elapsed })
    }
}
finally {
    Pop-Location
    $env:ArtifactsPath = $originalArtifactsPath
}

Write-Host ""
Write-Host "=== Summary ===" -ForegroundColor Yellow
foreach ($row in $results) {
    $color = switch ($row.Result) { 'passed' { 'Green' } 'failed' { 'Red' } default { 'DarkYellow' } }
    Write-Host ('{0,-12} {1,-8} {2:mm\:ss\.f}' -f $row.Scope, $row.Result, $row.Duration) -ForegroundColor $color
}

$allPassed = -not ($results | Where-Object Result -ne 'passed')
Write-Host ""
if ($allPassed) {
    Write-Host 'Result: PASSED' -ForegroundColor Green
    exit 0
}
Write-Host 'Result: FAILED' -ForegroundColor Red
exit 1
