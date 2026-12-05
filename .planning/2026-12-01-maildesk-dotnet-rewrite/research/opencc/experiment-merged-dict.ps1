<#
.SYNOPSIS
記憶體實驗：把 s2tw／s2twp 的字典群組在建置期合併成單一字典，比較輸出與記憶體。

.DESCRIPTION
OpenCC 1.4.2 對字典群組會在記憶體中另建匹配表，s2tw／s2twp 建立後的私有記憶體約 85 MB；
單一字典走快速路徑，不需要這張表。本實驗比較三種設定：
  original  官方的 s2tw.json／s2twp.json
  merged    只把分詞與第一段的 union 群組（STPhrases＋STPhrases_GeneratedFromRegionalPhrases）合併
            （同鍵以 STPhrases 為準，與 union「取最長、等長取第一份」相同，必然等價）
  flat      再把兩個 short_circuit 群組也攤平（[合併後的 STPhrases, STCharacters]、
            [TWPhrases, TWVariantsPhrases, TWVariants]）；先以 gen-dicts.mjs check-flat 確認
            沒有會讓 short_circuit 與最長匹配結果不同的鍵
每種設定都以自建的 opencc.exe 轉換語料並與黃金樣本逐位元組比較，再以量測工具的 memory 指令量記憶體。
需要先執行 run-comparison.ps1（使用它建置的量測工具與黃金樣本）。
#>
[CmdletBinding()]
param([Parameter(Mandatory)] [string] $EvalRoot)

$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [Text.UTF8Encoding]::new($false)
$here = $PSScriptRoot
$stage = Join-Path $EvalRoot 'native\stage'
$dictSrc = Join-Path $EvalRoot 'src\opencc\data\dictionary'
$generated = Join-Path $EvalRoot 'native\dict\STPhrases_GeneratedFromRegionalPhrases.txt'
$work = Join-Path $EvalRoot 'merged-dict'
$harness = Join-Path $EvalRoot 'harness-build\out\OpenCcHarness.exe'
$genDicts = Join-Path $here 'gen-dicts.mjs'
$openccDict = Join-Path $stage 'bin\opencc_dict.exe'
$corpus = Join-Path $here 'corpus\corpus.txt'
Remove-Item -Recurse -Force $work -ErrorAction SilentlyContinue
New-Item -ItemType Directory -Force $work | Out-Null
Copy-Item (Join-Path $stage 'share\opencc\*') $work

function New-MergedDict([string] $Name, [string[]] $Inputs) {
    $txt = Join-Path $work "$Name.txt"
    node $genDicts merge $txt @Inputs
    if ($LASTEXITCODE -ne 0) { throw "merge $Name 失敗" }
    & $openccDict --input $txt --output (Join-Path $work "$Name.ocd2") --from text --to ocd2
    if ($LASTEXITCODE -ne 0) { throw "opencc_dict $Name 失敗" }
    Remove-Item $txt
}

node $genDicts check-flat $dictSrc
$flatSafe = ($LASTEXITCODE -eq 0)

$stPhrases = Join-Path $dictSrc 'STPhrases.txt'
New-MergedDict 'STPhrasesMerged' @($stPhrases, $generated)
New-MergedDict 'FlatST' @($stPhrases, $generated, (Join-Path $dictSrc 'STCharacters.txt'))
New-MergedDict 'FlatTW' @((Join-Path $dictSrc 'TWVariantsPhrases.txt'), (Join-Path $dictSrc 'TWVariants.txt'))
New-MergedDict 'FlatTWP' @((Join-Path $dictSrc 'TWPhrases.txt'), (Join-Path $dictSrc 'TWVariantsPhrases.txt'), (Join-Path $dictSrc 'TWVariants.txt'))

function New-Config([string] $Path, [object] $Segmentation, [object[]] $Chain) {
    [ordered]@{
        name = [IO.Path]::GetFileNameWithoutExtension($Path)
        normalization = @([ordered]@{ dict = [ordered]@{ type = 'ocd2'; file = 'CJK_Compatibility_Ideographs.ocd2' } })
        segmentation = [ordered]@{ type = 'mmseg'; dict = $Segmentation }
        conversion_chain = @($Chain | ForEach-Object { [ordered]@{ dict = $_ } })
    } | ConvertTo-Json -Depth 10 | Set-Content -Encoding utf8NoBOM $Path
}
function Ocd2([string] $File) { [ordered]@{ type = 'ocd2'; file = $File } }
function ShortCircuit([object[]] $Dicts) { [ordered]@{ type = 'group'; match_policy = 'short_circuit'; dicts = $Dicts } }

$merged = Ocd2 'STPhrasesMerged.ocd2'
New-Config (Join-Path $work 's2tw-merged.json') $merged @((ShortCircuit @($merged, (Ocd2 'STCharacters.ocd2'))), (ShortCircuit @((Ocd2 'TWVariantsPhrases.ocd2'), (Ocd2 'TWVariants.ocd2'))))
New-Config (Join-Path $work 's2twp-merged.json') $merged @((ShortCircuit @($merged, (Ocd2 'STCharacters.ocd2'))), (ShortCircuit @((Ocd2 'TWPhrases.ocd2'), (Ocd2 'TWVariantsPhrases.ocd2'), (Ocd2 'TWVariants.ocd2'))))
New-Config (Join-Path $work 's2tw-flat.json') $merged @((Ocd2 'FlatST.ocd2'), (Ocd2 'FlatTW.ocd2'))
New-Config (Join-Path $work 's2twp-flat.json') $merged @((Ocd2 'FlatST.ocd2'), (Ocd2 'FlatTWP.ocd2'))

$rows = foreach ($cfg in 's2tw', 's2twp') {
    foreach ($variant in 'original', 'merged', 'flat') {
        $configPath = if ($variant -eq 'original') { Join-Path $stage "share\opencc\$cfg.json" } else { Join-Path $work "$cfg-$variant.json" }
        $out = Join-Path $work "out.$cfg.$variant.txt"
        & (Join-Path $stage 'bin\opencc.exe') -c $configPath -i $corpus -o $out
        if ($LASTEXITCODE -ne 0) { throw "opencc.exe $cfg-$variant 失敗" }
        $same = (Get-FileHash $out).Hash -eq (Get-FileHash (Join-Path $EvalRoot "results\golden.$cfg.txt")).Hash
        $m = (& $harness memory --native-dll (Join-Path $stage 'bin\opencc.dll') --configs $configPath) -join "`n" | ConvertFrom-Json
        [ordered]@{
            config = $cfg; variant = $variant; outputIdenticalToGolden = $same
            createMs = $m[1].createMs; privateMB = $m[1].memory.privateMB; baselinePrivateMB = $m[0].memory.privateMB
            addedPrivateMB = [math]::Round($m[1].memory.privateMB - $m[0].memory.privateMB, 1)
        }
    }
}
# 吞吐量：s2twp 的 original 與 flat 交替各跑五次（在獨立程序中），取中位數
$perfRuns = foreach ($i in 1..5) {
    foreach ($variant in 'original', 'flat') {
        $configPath = if ($variant -eq 'original') { Join-Path $stage 'share\opencc\s2twp.json' } else { Join-Path $work 's2twp-flat.json' }
        $r = (& $harness convert --engine native --config s2twp --in $corpus --out (Join-Path $work 'perf.tmp.txt') `
                --native-dll (Join-Path $stage 'bin\opencc.dll') --native-share (Join-Path $stage 'share\opencc') --native-config $configPath) -join "`n" | ConvertFrom-Json
        [pscustomobject]@{ variant = $variant; createMs = $r.createMs; coldCharsPerSec = $r.coldCharsPerSec; warmPerLineCharsPerSec = $r.warmPerLineCharsPerSec; wholeTextCharsPerSec = $r.wholeTextCharsPerSec; privateMBAfterConvert = $r.memAfterConvert.privateMB }
    }
}
function Get-Median([double[]] $Values) { $s = $Values | Sort-Object; return $s[[int][math]::Floor($s.Count / 2)] }
$perf = foreach ($g in ($perfRuns | Group-Object variant)) {
    [ordered]@{
        variant = $g.Name; config = 's2twp'; runs = $g.Count
        createMs = Get-Median $g.Group.createMs
        coldCharsPerSec = Get-Median $g.Group.coldCharsPerSec
        warmPerLineCharsPerSec = Get-Median $g.Group.warmPerLineCharsPerSec
        wholeTextCharsPerSec = Get-Median $g.Group.wholeTextCharsPerSec
        privateMBAfterConvert = Get-Median $g.Group.privateMBAfterConvert
    }
}

$dictBytes = [ordered]@{}
foreach ($n in 'STPhrasesMerged', 'FlatST', 'FlatTW', 'FlatTWP') { $dictBytes[$n] = (Get-Item (Join-Path $work "$n.ocd2")).Length }
$report = [ordered]@{ flattenEquivalenceCheckPassed = $flatSafe; dictBytes = $dictBytes; results = $rows; throughput = $perf; throughputRuns = $perfRuns }
$report | ConvertTo-Json -Depth 5 | Set-Content -Encoding utf8NoBOM (Join-Path $here 'results\merged-dict.json')
$rows | ForEach-Object { '{0,-6} {1,-9} 與黃金相同={2,-5} 建立 {3,7} ms  私有記憶體增加 {4,6} MB' -f $_.config, $_.variant, $_.outputIdenticalToGolden, $_.createMs, $_.addedPrivateMB }
$perf | ForEach-Object { "{0,-9} 建立 {1} ms  冷 {2:N0}  暖逐行 {3:N0}  整段 {4:N0} 字元/秒  私有 {5} MB" -f $_.variant, $_.createMs, $_.coldCharsPerSec, $_.warmPerLineCharsPerSec, $_.wholeTextCharsPerSec, $_.privateMBAfterConvert }
