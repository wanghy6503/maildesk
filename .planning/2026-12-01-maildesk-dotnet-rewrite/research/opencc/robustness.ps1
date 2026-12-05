<#
.SYNOPSIS
測試兩個候選方案在路徑含中文與空白、缺字典、字典或設定檔損毀時的行為。

.DESCRIPTION
每個情境複製一份乾淨的字典到 -WorkDir 下的獨立子目錄後破壞它，以量測工具（OpenCcHarness 的 open 指令）
在獨立的程序中建立轉換器並轉換一句，記錄結束代碼與輸出。結束代碼 0 表示成功、3 表示受管理的例外，
其他值（例如 0xC0000005、0xC0000409）表示程序當機。結果寫成 JSON。
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $Harness,          # OpenCcHarness.exe
    [Parameter(Mandatory)] [string] $NativeStage,      # build-opencc-native.ps1 的 stage 目錄
    [Parameter(Mandatory)] [string] $NetContentDir,    # OpenCCNET 輸出目錄（含 Dictionary 與 JiebaResource）
    [Parameter(Mandatory)] [string] $WorkDir,
    [Parameter(Mandatory)] [string] $OutFile
)

$ErrorActionPreference = 'Stop'
# 量測工具以 UTF-8 輸出 JSON
[Console]::OutputEncoding = [Text.UTF8Encoding]::new($false)
Remove-Item -Recurse -Force $WorkDir -ErrorAction SilentlyContinue
New-Item -ItemType Directory -Force $WorkDir | Out-Null
$results = [System.Collections.Generic.List[object]]::new()
# 需要詞組才能轉對的句子：字典損毀而被默默載入時，結果會明顯走樣（頭髮→頭發、後來→后來、記憶體→內存）
$sample = '她的头发很长，皇后后来发现内存不够，鼠标也坏了。'

function Invoke-Harness([string] $Engine, [string] $Label, [string[]] $HarnessArgs, [string] $Cwd) {
    Push-Location $Cwd
    try {
        $sw = [Diagnostics.Stopwatch]::StartNew()
        $out = (& $Harness @HarnessArgs 2>&1 | Out-String).Trim()
        $code = $LASTEXITCODE
        $ms = [math]::Round($sw.Elapsed.TotalMilliseconds)
    } finally { Pop-Location }
    $parsed = $null
    try { $parsed = $out | ConvertFrom-Json } catch { }
    $outcome = switch ($code) { 0 { '成功' } 3 { '受管理的例外' } default { '程序當機' } }
    $results.Add([ordered]@{
        engine = $Engine; scenario = $Label; exitCode = $code; exitCodeHex = ('0x{0:X8}' -f $code); outcome = $outcome; elapsedMs = $ms
        output = $(if ($parsed) { $parsed } else { $out })
    })
    Write-Host ("[{0}] {1}: {2} ({3})" -f $Engine, $Label, $outcome, ('0x{0:X8}' -f $code))
}

function New-NativeCopy([string] $Name) {
    $d = Join-Path $WorkDir "native\$Name"
    New-Item -ItemType Directory -Force $d | Out-Null
    Copy-Item -Recurse (Join-Path $NativeStage '*') $d
    return $d
}
function Invoke-Native([string] $Label, [string] $Dir, [string] $Cwd = $WorkDir) {
    Invoke-Harness 'native' $Label @('open', '--engine', 'native', '--config', 's2twp', '--text', $sample,
        '--native-dll', (Join-Path $Dir 'bin\opencc.dll'), '--native-share', (Join-Path $Dir 'share\opencc')) $Cwd
}
function New-NetCopy([string] $Name) {
    $d = Join-Path $WorkDir "openccnet\$Name"
    New-Item -ItemType Directory -Force $d | Out-Null
    Copy-Item -Recurse (Join-Path $NetContentDir 'Dictionary'), (Join-Path $NetContentDir 'JiebaResource') $d
    return $d
}
function Invoke-Net([string] $Label, [string] $Dir, [string] $Engine = 'openccnet-jieba') {
    Invoke-Harness $Engine $Label @('open', '--engine', $Engine, '--config', 's2twp', '--text', $sample,
        '--dict', (Join-Path $Dir 'Dictionary'), '--jieba', (Join-Path $Dir 'JiebaResource')) $WorkDir
}
function Set-RandomBytes([string] $Path, [int] $Seed) {
    $bytes = [byte[]]::new((Get-Item $Path).Length)
    [Random]::new($Seed).NextBytes($bytes)
    [IO.File]::WriteAllBytes($Path, $bytes)
}
function Set-Truncated([string] $Path) {
    $b = [IO.File]::ReadAllBytes($Path)
    [IO.File]::WriteAllBytes($Path, $b[0..([int]($b.Length / 2))])
}
function Set-Sprinkled([string] $Path, [int] $Seed) {
    # 保留開頭 64 位元組（格式標頭），之後每 97 個位元組改掉一個
    $b = [IO.File]::ReadAllBytes($Path)
    $r = [Random]::new($Seed)
    for ($i = 64; $i -lt $b.Length; $i += 97) { $b[$i] = [byte]$r.Next(256) }
    [IO.File]::WriteAllBytes($Path, $b)
}

# ---------- 原生 C API ----------
$d = New-NativeCopy '路徑 測試\使用者 王小明\OpenCC 資料'; Invoke-Native '安裝路徑含中文與空白' $d
$d = New-NativeCopy 'missing'; Remove-Item "$d\share\opencc\STPhrases.ocd2"; Invoke-Native '缺 STPhrases.ocd2' $d
$plant = Join-Path $WorkDir 'native\cwd-with-dict'; New-Item -ItemType Directory -Force $plant | Out-Null
Copy-Item "$NativeStage\share\opencc\STPhrases.ocd2" $plant
Invoke-Native '缺 STPhrases.ocd2，但目前目錄有同名檔' $d $plant
$d = New-NativeCopy 'truncated'; Set-Truncated "$d\share\opencc\STPhrases.ocd2"; Invoke-Native 'STPhrases.ocd2 截斷一半' $d
$d = New-NativeCopy 'random'; Set-RandomBytes "$d\share\opencc\STPhrases.ocd2" 1; Invoke-Native 'STPhrases.ocd2 整檔隨機位元組' $d
$d = New-NativeCopy 'sprinkled'; Set-Sprinkled "$d\share\opencc\STPhrases.ocd2" 2; Invoke-Native 'STPhrases.ocd2 標頭完整、內容零星損毀' $d
$d = New-NativeCopy 'sprinkled-small'; Set-Sprinkled "$d\share\opencc\TWVariants.ocd2" 3; Invoke-Native 'TWVariants.ocd2 標頭完整、內容零星損毀' $d
$d = New-NativeCopy 'zero'; [IO.File]::WriteAllBytes("$d\share\opencc\STPhrases.ocd2", [byte[]]::new(0)); Invoke-Native 'STPhrases.ocd2 為空檔' $d
$d = New-NativeCopy 'badjson'; $f = "$d\share\opencc\s2twp.json"; [IO.File]::WriteAllText($f, ([IO.File]::ReadAllText($f)).Substring(0, 200)); Invoke-Native '設定檔 JSON 截斷' $d
$d = New-NativeCopy 'badtype'; $f = "$d\share\opencc\s2twp.json"; $t = [IO.File]::ReadAllText($f).Replace('"ocd2", "file": "TWPhrases', '"nosuchtype", "file": "TWPhrases'); [IO.File]::WriteAllText($f, $t); Invoke-Native '設定檔使用不支援的字典類型' $d
$d = New-NativeCopy 'noconfig'; Remove-Item "$d\share\opencc\s2twp.json"; Invoke-Native '缺設定檔' $d
$d = New-NativeCopy 'nodll'; Remove-Item "$d\bin\opencc.dll"; Invoke-Native '缺 opencc.dll' $d

# ---------- OpenCCNET ----------
$d = New-NetCopy '路徑 測試\使用者 王小明\OpenCC 資料'; Invoke-Net '字典路徑含中文與空白' $d; Invoke-Net '字典路徑含中文與空白' $d 'openccnet-maxmatch'
$d = New-NetCopy 'missing'; Remove-Item "$d\Dictionary\STPhrases.txt"; Invoke-Net '缺 STPhrases.txt' $d
$d = New-NetCopy 'missing-jieba'; Remove-Item "$d\JiebaResource\dict.txt"; Invoke-Net '缺 JiebaResource\dict.txt' $d
$d = New-NetCopy 'random'; Set-RandomBytes "$d\Dictionary\STPhrases.txt" 1; Invoke-Net 'STPhrases.txt 整檔隨機位元組' $d
$d = New-NetCopy 'truncated'; Set-Truncated "$d\Dictionary\STPhrases.txt"; Invoke-Net 'STPhrases.txt 截斷一半' $d
$d = New-NetCopy 'zero'; [IO.File]::WriteAllBytes("$d\Dictionary\STPhrases.txt", [byte[]]::new(0)); Invoke-Net 'STPhrases.txt 為空檔' $d
$d = New-NetCopy 'jieba-random'; Set-RandomBytes "$d\JiebaResource\prob_emit.json" 4; Invoke-Net 'JiebaResource\prob_emit.json 隨機位元組' $d

$results | ConvertTo-Json -Depth 6 | Set-Content -Encoding utf8NoBOM $OutFile
