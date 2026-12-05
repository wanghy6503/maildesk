<#
.SYNOPSIS
執行 OpenCC 候選方案的完整比較：黃金樣本、逐句一致率、原因分類、效能、執行緒安全、邊界輸入與損毀情境。

.DESCRIPTION
前置步驟（同一個 -EvalRoot）：
  pwsh fetch-sources.ps1 -EvalRoot <root>
  pwsh build-opencc-native.ps1 -SourceDir <root>\src\opencc -WorkDir <root>\native `
       -OfficialResourcesDir <root>\x-resources -OfficialShareDir <root>\x-portable\share\opencc
本指令稿接著：
  1. 把 harness\ 複製到 <root>\harness-build 建置（NuGet 套件還原到 <root>\nuget-packages）
  2. 重新產生語料（固定種子，結果相同）到本目錄的 corpus\
  3. 以官方可攜式命令列工具產生 s2tw、s2twp 的黃金樣本；另以自建的命令列工具轉一次
  4. 原生 C API、OpenCCNET（Jieba、最大匹配）各自在獨立程序中轉換語料，重複 -Runs 次取中位數
  5. 以官方引擎載入 OpenCCNET 內附的字典，用來把差異分成字典、分詞、演算法三類
  6. 一致率摘要、原因分類、執行緒安全、邊界輸入、損毀情境，寫到本目錄的 results\
比較用的完整輸出與逐行不一致明細留在 <root>\results，不放進存放庫。
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $EvalRoot,
    [int] $Runs = 5
)

$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [Text.UTF8Encoding]::new($false)
$here = $PSScriptRoot
$EvalRoot = (Resolve-Path $EvalRoot).Path
$stage = Join-Path $EvalRoot 'native\stage'
$portable = Join-Path $EvalRoot 'x-portable'
$results = Join-Path $EvalRoot 'results'
$summaryDir = Join-Path $here 'results'
$corpusDir = Join-Path $here 'corpus'
New-Item -ItemType Directory -Force $results, $summaryDir | Out-Null

function Invoke-Native {
    param([string] $File, [string[]] $Arguments)
    $out = & $File @Arguments
    if ($LASTEXITCODE -ne 0) { throw "$File 結束代碼 $LASTEXITCODE`n$out" }
    return $out
}

# 1. 量測工具
$hb = Join-Path $EvalRoot 'harness-build'
Remove-Item -Recurse -Force $hb -ErrorAction SilentlyContinue
New-Item -ItemType Directory -Force $hb | Out-Null
Copy-Item (Join-Path $here 'harness\*') $hb
$env:NUGET_PACKAGES = Join-Path $EvalRoot 'nuget-packages'
Invoke-Native dotnet @('build', $hb, '-c', 'Release', '-o', (Join-Path $hb 'out'), '-nologo', '-v:q') | Out-Null
$harness = Join-Path $hb 'out\OpenCcHarness.exe'
$netOut = Join-Path $hb 'out'
$vulnerable = (& dotnet list (Join-Path $hb 'OpenCcHarness.csproj') package --include-transitive --vulnerable 2>&1) -join "`n"
$transitive = (& dotnet list (Join-Path $hb 'OpenCcHarness.csproj') package --include-transitive 2>&1) -join "`n"

# 2. 語料
Invoke-Native node @((Join-Path $here 'make-corpus.mjs'), (Join-Path $EvalRoot 'src\opencc'), $corpusDir) | Write-Host
$corpus = Join-Path $corpusDir 'corpus.txt'
$meta = Join-Path $corpusDir 'corpus-meta.tsv'

# 3. 黃金樣本與自建命令列工具
foreach ($cfg in 's2tw', 's2twp') {
    Invoke-Native (Join-Path $portable 'bin\opencc.exe') @('-c', (Join-Path $portable "share\opencc\$cfg.json"), '-i', $corpus, '-o', (Join-Path $results "golden.$cfg.txt")) | Out-Null
    Invoke-Native (Join-Path $stage 'bin\opencc.exe') @('-c', (Join-Path $stage "share\opencc\$cfg.json"), '-i', $corpus, '-o', (Join-Path $results "built-cli.$cfg.txt")) | Out-Null
}

# 4. 候選方案的轉換與效能
$engineArgs = @{
    'native'             = @('--native-dll', (Join-Path $stage 'bin\opencc.dll'), '--native-share', (Join-Path $stage 'share\opencc'))
    'openccnet-jieba'    = @('--dict', (Join-Path $netOut 'Dictionary'), '--jieba', (Join-Path $netOut 'JiebaResource'))
    'openccnet-maxmatch' = @('--dict', (Join-Path $netOut 'Dictionary'), '--jieba', (Join-Path $netOut 'JiebaResource'))
}
$perfRuns = [System.Collections.Generic.List[object]]::new()
foreach ($run in 1..$Runs) {
    foreach ($engine in 'native', 'openccnet-jieba', 'openccnet-maxmatch') {
        foreach ($cfg in 's2tw', 's2twp') {
            $outFile = if ($run -eq 1) { Join-Path $results "$engine.$cfg.txt" } else { Join-Path $results "run.tmp.txt" }
            $json = Invoke-Native $harness (@('convert', '--engine', $engine, '--config', $cfg, '--in', $corpus, '--out', $outFile) + $engineArgs[$engine])
            $r = ($json -join "`n") | ConvertFrom-Json
            $r | Add-Member run $run
            $perfRuns.Add($r)
        }
    }
}
Remove-Item (Join-Path $results 'run.tmp.txt') -ErrorAction SilentlyContinue

function Get-Median([double[]] $Values) {
    $s = $Values | Sort-Object
    return $s[[int][math]::Floor($s.Count / 2)]
}
$perf = foreach ($g in ($perfRuns | Group-Object engine, config)) {
    $x = $g.Group
    [ordered]@{
        engine = $x[0].engine; config = $x[0].config; runs = $x.Count; utf16Chars = $x[0].utf16Chars; lines = $x[0].lines
        createMs = Get-Median $x.createMs
        secondCreateMs = Get-Median $x.secondCreateMs
        coldMs = Get-Median $x.coldMs
        coldCharsPerSec = Get-Median $x.coldCharsPerSec
        warmPerLineCharsPerSec = Get-Median $x.warmPerLineCharsPerSec
        wholeTextCharsPerSec = Get-Median $x.wholeTextCharsPerSec
        privateMBAfterCreate = Get-Median ($x | ForEach-Object { $_.memAfterCreate.privateMB })
        privateMBAfterConvert = Get-Median ($x | ForEach-Object { $_.memAfterConvert.privateMB })
        workingSetMBAfterConvert = Get-Median ($x | ForEach-Object { $_.memAfterConvert.workingSetMB })
        managedHeapMBAfterConvert = Get-Median ($x | ForEach-Object { $_.memAfterConvert.managedHeapMB })
        privateMBBaseline = Get-Median ($x | ForEach-Object { $_.memBefore.privateMB })
        wholeTextEqualsLineByLine = @($x.wholeTextEqualsLineByLine | Select-Object -Unique)
    }
}
[ordered]@{ note = '每個引擎與設定各在獨立程序中執行；數值為各次執行的中位數。冷＝建立後第一次處理整份語料；暖＝之後逐行處理五次的中位數；整段＝整份語料合成一個字串。'; medians = $perf; runs = $perfRuns } |
    ConvertTo-Json -Depth 6 | Set-Content -Encoding utf8NoBOM (Join-Path $summaryDir 'perf.json')

# 5. 官方引擎＋OpenCCNET 字典（OpenCC 1.1 時代的轉換鏈），用來分離字典與演算法的影響
$nd = Join-Path $EvalRoot 'netdict-opencc'
Remove-Item -Recurse -Force $nd -ErrorAction SilentlyContinue
New-Item -ItemType Directory -Force $nd | Out-Null
foreach ($f in 'STPhrases', 'STCharacters', 'TWVariants', 'TWPhrasesIT', 'TWPhrasesName', 'TWPhrasesOther') {
    Copy-Item (Join-Path $netOut "Dictionary\$f.txt") $nd
}
function New-TextDict([string] $File) { [ordered]@{ type = 'text'; file = $File } }
function New-Group([object[]] $Dicts) { [ordered]@{ type = 'group'; match_policy = 'short_circuit'; dicts = $Dicts } }
$stStage = [ordered]@{ dict = (New-Group @((New-TextDict 'STPhrases.txt'), (New-TextDict 'STCharacters.txt'))) }
$twStage = [ordered]@{ dict = (New-TextDict 'TWVariants.txt') }
$phraseStage = [ordered]@{ dict = (New-Group @((New-TextDict 'TWPhrasesIT.txt'), (New-TextDict 'TWPhrasesName.txt'), (New-TextDict 'TWPhrasesOther.txt'))) }
$seg = [ordered]@{ type = 'mmseg'; dict = (New-TextDict 'STPhrases.txt') }
[ordered]@{ name = 's2tw with OpenCCNET 1.1.0 dictionaries'; segmentation = $seg; conversion_chain = @($stStage, $twStage) } |
    ConvertTo-Json -Depth 8 | Set-Content -Encoding utf8NoBOM (Join-Path $nd 's2tw.json')
[ordered]@{ name = 's2twp with OpenCCNET 1.1.0 dictionaries'; segmentation = $seg; conversion_chain = @($stStage, $phraseStage, $twStage) } |
    ConvertTo-Json -Depth 8 | Set-Content -Encoding utf8NoBOM (Join-Path $nd 's2twp.json')
foreach ($cfg in 's2tw', 's2twp') {
    Invoke-Native (Join-Path $stage 'bin\opencc.exe') @('-c', (Join-Path $nd "$cfg.json"), '-i', $corpus, '-o', (Join-Path $results "opencc-netdict.$cfg.txt")) | Out-Null
}

# 6. 一致率與原因分類
Invoke-Native node @((Join-Path $here 'compare.mjs'), $corpus, $meta, $results, $summaryDir, (Join-Path $results 'details'),
    'built-cli', 'native', 'openccnet-jieba', 'openccnet-maxmatch', 'opencc-netdict') | Write-Host
Invoke-Native node @((Join-Path $here 'classify.mjs'), $corpus, $meta, $results, $summaryDir) | Out-Null

# 7. 執行緒安全：同一個轉換器同時給 8 個執行緒使用
$parallel = foreach ($engine in 'native', 'openccnet-jieba', 'openccnet-maxmatch') {
    $json = Invoke-Native $harness (@('parallel', '--engine', $engine, '--config', 's2twp', '--threads', '8', '--rounds', '5', '--in', $corpus) + $engineArgs[$engine])
    ($json -join "`n") | ConvertFrom-Json
}
$parallel | ConvertTo-Json -Depth 5 | Set-Content -Encoding utf8NoBOM (Join-Path $summaryDir 'parallel.json')

# 8. 原生 C API 的邊界輸入
$edge = Invoke-Native $harness @('edge', '--native-dll', (Join-Path $stage 'bin\opencc.dll'), '--native-share', (Join-Path $stage 'share\opencc'))
($edge -join "`n") | Set-Content -Encoding utf8NoBOM (Join-Path $summaryDir 'edge.json')

# 9. 路徑、缺檔與損毀
& (Join-Path $here 'robustness.ps1') -Harness $harness -NativeStage $stage -NetContentDir $netOut `
    -WorkDir (Join-Path $EvalRoot 'robust') -OutFile (Join-Path $summaryDir 'robustness.json')

# 10. 環境與套件資訊
$cpu = (Get-CimInstance Win32_Processor | Select-Object -First 1).Name.Trim()
[ordered]@{
    date = (Get-Date).ToString('yyyy-MM-dd HH:mm zzz')
    os = [Environment]::OSVersion.VersionString
    cpu = $cpu
    logicalProcessors = [Environment]::ProcessorCount
    memoryGB = [math]::Round((Get-CimInstance Win32_ComputerSystem).TotalPhysicalMemory / 1GB)
    dotnetSdk = (dotnet --version)
    node = (node --version)
    nativeManifest = (Get-Content -Raw (Join-Path $stage 'manifest.json') | ConvertFrom-Json)
    openccnetOutput = [ordered]@{
        totalMB = [math]::Round(((Get-ChildItem -Recurse -File $netOut | Where-Object { $_.Name -notlike 'OpenCcHarness*' } | Measure-Object Length -Sum).Sum) / 1MB, 1)
        dictionaryMB = [math]::Round(((Get-ChildItem -Recurse -File (Join-Path $netOut 'Dictionary') | Measure-Object Length -Sum).Sum) / 1MB, 2)
        jiebaResourceMB = [math]::Round(((Get-ChildItem -Recurse -File (Join-Path $netOut 'JiebaResource') | Measure-Object Length -Sum).Sum) / 1MB, 2)
        assemblies = @(Get-ChildItem (Join-Path $netOut '*.dll') | Where-Object { $_.Name -notlike 'OpenCcHarness*' } | ForEach-Object { [ordered]@{ name = $_.Name; bytes = $_.Length } })
    }
    openccnetTransitive = $transitive
    openccnetVulnerable = $vulnerable
} | ConvertTo-Json -Depth 8 | Set-Content -Encoding utf8NoBOM (Join-Path $summaryDir 'environment.json')

'完成：摘要在 ' + $summaryDir
