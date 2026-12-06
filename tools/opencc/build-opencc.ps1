#requires -Version 7.0
<#
.SYNOPSIS
    由釘選的原始碼建置 MailDesk 隨附的 OpenCC：x64 的 opencc.dll、攤平後的 s2tw／s2twp 字典與設定檔、清單與授權檔。

.DESCRIPTION
    前置步驟是 fetch-sources.ps1（取得原始碼與官方可攜包）。本指令稿：

    1. 確認原始碼的 HEAD 是 opencc-pin.json 的 commit、工作樹乾淨；只讀取原始碼，不寫入、不執行其中的指令稿。
    2. 以 Visual Studio 內附的 CMake 與 MSVC 建置 libopencc、opencc（命令列工具）、opencc_dict：
       - /MT 靜態連結 C/C++ 執行階段，DLL 只相依 KERNEL32.dll，不必隨附 VC++ 可轉散發套件；
       - /Brepro 讓同一工具鏈的重複建置產生相同的位元組；
       - /d1trimfile 把編進程式的原始碼路徑（marisa 的錯誤訊息使用 __FILE__）改成相對路徑，
         產物因此不含建置機器的目錄，換目錄建置的雜湊也相同；
       - /utf-8：原始碼的註解含 UTF-8 中文，在 cp950 的系統上不加會出現 C4819，雙位元組字碼頁甚至可能吞掉註解結尾的換行。
       OpenCC 的字典建置規則需要 Python；這裡以 cmake/no-python-provider.cmake 攔截 find_package(Python3)、不建 Dictionaries 目標，
       字典改以 opencc_dict 編譯，兩份衍生字典以 gen-dicts.mjs（Node）產生。
    3. 編譯字典並與官方可攜包的 .ocd2 逐位元組比對；官方設定檔與可攜包的設定檔比對（忽略 CRLF）。
    4. 以 gen-dicts.mjs check-flat 確認攤平不會改變結果（有任何例外就失敗），再把 s2tw／s2twp 的字典群組攤平成單一字典：
       單一字典走 OpenCC 的快速路徑，不在記憶體中另建匹配表（建立後的私有記憶體約從 87 MB 降到 12 MB）。
    5. 以建置出的命令列工具轉換黃金樣本的語料：官方設定與攤平設定的輸出必須逐位元組相同，也必須等於黃金樣本的期望輸出。
    6. 確認 DLL 只相依 KERNEL32.dll，把隨附的檔案寫到 -OutputDir（預設是存放庫的 third_party/opencc，先清空），
       並寫出 manifest.json：版本、commit、建置參數、工具鏈、每個檔案的大小與 SHA-256、引擎版本與字典版本。

    -WorkDir 放建置樹與中間檔，應該是存放庫以外的目錄；已存在時先清空。命令列工具與中間檔都不會進入 -OutputDir。

.EXAMPLE
    $root = "$env:TEMP\maildesk-opencc"
    pwsh tools/opencc/fetch-sources.ps1 -WorkRoot $root
    pwsh tools/opencc/build-opencc.ps1 -SourceDir $root\src\opencc -PortableDir $root\x-portable -WorkDir $root\build
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $SourceDir,
    [Parameter(Mandatory)] [string] $PortableDir,
    [Parameter(Mandatory)] [string] $WorkDir,
    [string] $OutputDir
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$tools = $PSScriptRoot
$repoRoot = (Resolve-Path (Join-Path $tools '..\..')).Path
if (-not $OutputDir) { $OutputDir = Join-Path $repoRoot 'third_party\opencc' }
$goldenDir = Join-Path $repoRoot 'tests\MailDesk.Infrastructure.Tests\Conversion\Golden'
$pin = Get-Content -Raw (Join-Path $tools 'opencc-pin.json') | ConvertFrom-Json
$genDicts = Join-Path $tools 'gen-dicts.mjs'
$utf8 = [Text.UTF8Encoding]::new($false)

# 編進 DLL 的 PKGDATADIR 是 OpenCC 找不到字典時的最後一個後備位置；選一個只有系統管理員可寫入的路徑。
# MailDesk 在建立轉換器前核對每個字典都存在，正常情況下不會走到後備位置。
$installPrefix = 'C:/Program Files/MailDesk/opencc'

function Invoke-Native {
    param([string] $File, [string[]] $Arguments)
    & $File @Arguments
    if ($LASTEXITCODE -ne 0) { throw "$File exited with code $LASTEXITCODE" }
}

function Get-Sha256([string] $Path) { (Get-FileHash -Algorithm SHA256 $Path).Hash.ToLowerInvariant() }

function Write-TextFile([string] $Path, [string] $Text) {
    [IO.File]::WriteAllText($Path, ($Text -replace "`r`n", "`n"), $utf8)
}

function Get-Sha256OfText([string] $Text) {
    $bytes = $utf8.GetBytes($Text)
    return [Convert]::ToHexStringLower([Security.Cryptography.SHA256]::HashData($bytes))
}

$SourceDir = (Resolve-Path $SourceDir).Path
$PortableDir = (Resolve-Path $PortableDir).Path
Remove-Item -Recurse -Force $WorkDir -ErrorAction SilentlyContinue
New-Item -ItemType Directory -Force $WorkDir | Out-Null
$WorkDir = (Resolve-Path $WorkDir).Path
$officialShare = Join-Path $PortableDir 'share\opencc'

# 1. 原始碼必須是釘選的版本
$head = (git -C $SourceDir rev-parse HEAD).Trim()
if ($head -ne $pin.commit) { throw "Source HEAD is $head, expected $($pin.commit)" }
$dirty = git -C $SourceDir status --porcelain
if ($dirty) { throw "The source working tree has changes:`n$dirty" }

# 2. Visual Studio 內附的 CMake、dumpbin 與版本
$vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
$vs = & $vswhere -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -format json | ConvertFrom-Json | Select-Object -First 1
if (-not $vs) { throw 'Visual Studio with the VC x64 tools was not found' }
$vsPath = $vs.installationPath
$cmake = Join-Path $vsPath 'Common7\IDE\CommonExtensions\Microsoft\CMake\CMake\bin\cmake.exe'
$vcTools = (Get-Content (Join-Path $vsPath 'VC\Auxiliary\Build\Microsoft.VCToolsVersion.default.txt')).Trim()
$dumpbin = Join-Path $vsPath "VC\Tools\MSVC\$vcTools\bin\Hostx64\x64\dumpbin.exe"

# 3. 設定與建置
$buildDir = Join-Path $WorkDir 'cmake'
$provider = (Join-Path $tools 'cmake\no-python-provider.cmake') -replace '\\', '/'
$cxxFlagsTemplate = '/DWIN32 /D_WINDOWS /W3 /GR /EHsc /utf-8 /Brepro /d1trimfile:<source>\'
$cxxFlags = $cxxFlagsTemplate.Replace('<source>', $SourceDir)
$cmakeOptions = @(
    '-G', 'Visual Studio 17 2022', '-A', 'x64',
    '-DBUILD_SHARED_LIBS=ON', '-DENABLE_GTEST=OFF', '-DENABLE_BENCHMARK=OFF',
    '-DBUILD_OPENCC_JIEBA_PLUGIN=OFF', '-DBUILD_PYTHON=OFF',
    # OpenCC 宣告的 cmake_minimum_required 讓 CMP0091 預設為 OLD，必須明確開啟才會採用 CMAKE_MSVC_RUNTIME_LIBRARY
    '-DCMAKE_POLICY_DEFAULT_CMP0091=NEW', '-DCMAKE_MSVC_RUNTIME_LIBRARY=MultiThreaded',
    '-DCMAKE_SHARED_LINKER_FLAGS=/Brepro', '-DCMAKE_EXE_LINKER_FLAGS=/Brepro',
    "-DCMAKE_INSTALL_PREFIX=$installPrefix"
)
Invoke-Native $cmake (@('-S', $SourceDir, '-B', $buildDir, "-DCMAKE_PROJECT_TOP_LEVEL_INCLUDES=$provider", "-DCMAKE_CXX_FLAGS=$cxxFlags") + $cmakeOptions)
Invoke-Native $cmake @('--build', $buildDir, '--config', 'Release', '--target', 'libopencc', 'opencc', 'opencc_dict', '--', '-m', '-v:minimal', '-nologo')

# 命令列工具動態連結 opencc.dll，放在同一個目錄才能執行
$bin = Join-Path $WorkDir 'bin'
New-Item -ItemType Directory -Force $bin | Out-Null
Copy-Item (Join-Path $buildDir 'src\Release\opencc.dll'), (Join-Path $buildDir 'src\tools\Release\opencc.exe'), (Join-Path $buildDir 'src\tools\Release\opencc_dict.exe') $bin
$dll = Join-Path $bin 'opencc.dll'
$openccExe = Join-Path $bin 'opencc.exe'
$openccDict = Join-Path $bin 'opencc_dict.exe'

$compilerFile = Get-ChildItem -Recurse (Join-Path $buildDir 'CMakeFiles') -Filter 'CMakeCXXCompiler.cmake' | Select-Object -First 1
$msvc = [regex]::Match((Get-Content -Raw $compilerFile.FullName), 'set\(CMAKE_CXX_COMPILER_VERSION "([^"]+)"\)').Groups[1].Value
$windowsSdk = [regex]::Match((Get-Content -Raw (Join-Path $buildDir 'src\libopencc.vcxproj')), '<WindowsTargetPlatformVersion>([^<]+)</WindowsTargetPlatformVersion>').Groups[1].Value

# 產物不得含建置機器上的目錄
$dllText = [Text.Encoding]::Latin1.GetString([IO.File]::ReadAllBytes($dll))
foreach ($dir in $SourceDir, $WorkDir) {
    if ($dllText.Contains($dir, [StringComparison]::OrdinalIgnoreCase) -or $dllText.Contains(($dir -replace '\\', '/'), [StringComparison]::OrdinalIgnoreCase)) {
        throw "opencc.dll contains the build path $dir"
    }
}

# 4. 字典：原始的文字字典以 opencc_dict 編譯；兩份衍生字典以 Node 產生後再編譯
$dictSrc = Join-Path $SourceDir 'data\dictionary'
$dictWork = Join-Path $WorkDir 'dict'
New-Item -ItemType Directory -Force $dictWork | Out-Null
function Build-Ocd2([string] $TextFile, [string] $Name) {
    Invoke-Native $openccDict @('--input', $TextFile, '--output', (Join-Path $dictWork "$Name.ocd2"), '--from', 'text', '--to', 'ocd2')
}
$rawDicts = 'CJK_Compatibility_Ideographs', 'STCharacters', 'STPhrases', 'TSCharacters', 'TSPhrases', 'TWPhrases', 'TWVariantsPhrases', 'TWVariants'
foreach ($d in $rawDicts) {
    Copy-Item (Join-Path $dictSrc "$d.txt") $dictWork
    Build-Ocd2 (Join-Path $dictWork "$d.txt") $d
}
Invoke-Native node @($genDicts, 'tofu', (Join-Path $dictWork 'TSCharacters.txt'), (Join-Path $dictWork 'TSCharactersExt.txt'))
Build-Ocd2 (Join-Path $dictWork 'TSCharactersExt.txt') 'TSCharactersExt'
$generated = Join-Path $dictWork 'STPhrases_GeneratedFromRegionalPhrases.txt'
Invoke-Native node @($genDicts, 'regional',
    '--opencc', $openccExe,
    '--config', (Join-Path $SourceDir 'data\config\t2s.json'),
    '--dict-dir', $dictWork,
    '--output', $generated,
    '--input', ((Join-Path $dictSrc 'HKPhrases.txt') -replace '\\', '/'),
    '--input', ((Join-Path $dictSrc 'TWPhrases.txt') -replace '\\', '/'))
Build-Ocd2 $generated 'STPhrases_GeneratedFromRegionalPhrases'

foreach ($d in $rawDicts + 'TSCharactersExt', 'STPhrases_GeneratedFromRegionalPhrases') {
    if ((Get-Sha256 (Join-Path $dictWork "$d.ocd2")) -ne (Get-Sha256 (Join-Path $officialShare "$d.ocd2"))) {
        throw "$d.ocd2 differs from the official portable package"
    }
}
# 官方可攜包的設定檔是 CRLF 行尾，內容相同
$officialConfigs = Join-Path $WorkDir 'official'
New-Item -ItemType Directory -Force $officialConfigs | Out-Null
foreach ($c in 's2tw.json', 's2twp.json') {
    $mine = (Get-Content -Raw (Join-Path $SourceDir "data\config\$c")) -replace "`r", ''
    $theirs = (Get-Content -Raw (Join-Path $officialShare $c)) -replace "`r", ''
    if ($mine -cne $theirs) { throw "$c differs from the official portable package" }
    Copy-Item (Join-Path $SourceDir "data\config\$c") $officialConfigs
}
foreach ($d in 'CJK_Compatibility_Ideographs', 'STPhrases', 'STPhrases_GeneratedFromRegionalPhrases', 'STCharacters', 'TWPhrases', 'TWVariantsPhrases', 'TWVariants') {
    Copy-Item (Join-Path $dictWork "$d.ocd2") $officialConfigs
}
'All compiled dictionaries and configs are identical to the official portable package.'

# 5. 攤平：先確認 short_circuit 群組攤平後結果不變，再合併
$txt = { param($Name) Join-Path $dictWork "$Name.txt" }
Invoke-Native node @($genDicts, 'check-flat',
    "$(& $txt STPhrases)+$generated,$(& $txt STCharacters)",
    "$(& $txt TWPhrases),$(& $txt TWVariantsPhrases),$(& $txt TWVariants)")

$stage = Join-Path $WorkDir 'stage'
New-Item -ItemType Directory -Force $stage | Out-Null
$flatDicts = [ordered]@{
    # 分詞：STPhrases 與衍生詞組的 union（同鍵以 STPhrases 為準，與 union「取最長、等長取第一份」相同）
    STPhrasesMerged = @((& $txt STPhrases), $generated)
    # 第一段：[union(STPhrases, 衍生詞組), STCharacters] 的 short_circuit
    STFlat          = @((& $txt STPhrases), $generated, (& $txt STCharacters))
    # s2tw 的第二段：[TWVariantsPhrases, TWVariants]
    TWFlat          = @((& $txt TWVariantsPhrases), (& $txt TWVariants))
    # s2twp 的第二段：[TWPhrases, TWVariantsPhrases, TWVariants]
    TWPFlat         = @((& $txt TWPhrases), (& $txt TWVariantsPhrases), (& $txt TWVariants))
}
foreach ($name in $flatDicts.Keys) {
    $merged = Join-Path $dictWork "$name.txt"
    Invoke-Native node (@($genDicts, 'merge', $merged) + $flatDicts[$name])
    Build-Ocd2 $merged $name
    Copy-Item (Join-Path $dictWork "$name.ocd2") $stage
}
Copy-Item (Join-Path $dictWork 'CJK_Compatibility_Ideographs.ocd2') $stage

function New-FlatConfig([string] $Name, [string] $Title, [string] $SecondStage) {
    $config = [ordered]@{
        name              = $Title
        normalization     = @([ordered]@{ dict = [ordered]@{ type = 'ocd2'; file = 'CJK_Compatibility_Ideographs.ocd2' } })
        segmentation      = [ordered]@{ type = 'mmseg'; dict = [ordered]@{ type = 'ocd2'; file = 'STPhrasesMerged.ocd2' } }
        conversion_chain  = @(
            [ordered]@{ dict = [ordered]@{ type = 'ocd2'; file = 'STFlat.ocd2' } }
            [ordered]@{ dict = [ordered]@{ type = 'ocd2'; file = $SecondStage } }
        )
    }
    Write-TextFile (Join-Path $stage "$Name.json") (($config | ConvertTo-Json -Depth 10) + "`n")
}
New-FlatConfig 's2tw' 'Simplified Chinese to Traditional Chinese (Taiwan Standard), flattened dictionaries' 'TWFlat.ocd2'
New-FlatConfig 's2twp' 'Simplified Chinese to Traditional Chinese (Taiwan Standard, with Taiwan Phrases), flattened dictionaries' 'TWPFlat.ocd2'

# 6. 等價：官方設定與攤平設定對語料的輸出逐位元組相同，也等於黃金樣本
$corpus = Join-Path $goldenDir 'corpus.txt'
$outputs = Join-Path $WorkDir 'outputs'
New-Item -ItemType Directory -Force $outputs | Out-Null
foreach ($c in 's2tw', 's2twp') {
    $official = Join-Path $outputs "official.$c.txt"
    $flat = Join-Path $outputs "flat.$c.txt"
    Invoke-Native $openccExe @('-c', (Join-Path $officialConfigs "$c.json"), '-i', $corpus, '-o', $official)
    Invoke-Native $openccExe @('-c', (Join-Path $stage "$c.json"), '-i', $corpus, '-o', $flat)
    if ((Get-Sha256 $official) -ne (Get-Sha256 $flat)) { throw "The flattened $c configuration changes the output on the corpus" }
    $expected = Join-Path $goldenDir "expected-$c.txt"
    if (Test-Path $expected) {
        $actualText = (Get-Content -Raw $flat) -replace "`r", ''
        if ($actualText -cne (Get-Content -Raw $expected)) { throw "The $c output differs from the golden sample $expected" }
    }
    else {
        Write-Warning "Golden sample $expected does not exist; run make-golden.ps1"
    }
}
'Flattened configurations produce output identical to the official configurations and the golden samples.'

# 7. DLL 的相依與匯出
$dependents = @((& $dumpbin /nologo /dependents $dll) | Where-Object { $_ -match '^\s+\S+\.dll\s*$' } | ForEach-Object { $_.Trim() })
if (($dependents -join ',') -ne 'KERNEL32.dll') { throw "opencc.dll depends on $($dependents -join ', '); only KERNEL32.dll is allowed" }
$exports = @((& $dumpbin /nologo /exports $dll) | Where-Object { $_ -match '\s(opencc_\w+)\s*$' } | ForEach-Object { $Matches[1] })
Copy-Item $dll $stage

# 8. 授權檔：OpenCC 本身，以及編進 DLL 的 marisa-trie、darts-clone、RapidJSON
$licenses = Join-Path $stage 'licenses'
New-Item -ItemType Directory -Force $licenses | Out-Null
Copy-Item (Join-Path $SourceDir 'LICENSE') (Join-Path $stage 'LICENSE')
Copy-Item (Join-Path $SourceDir 'deps\marisa-0.3.1\COPYING.md') (Join-Path $licenses 'marisa-trie.md')
Copy-Item (Join-Path $SourceDir 'deps\darts-clone-0.32h\COPYING.md') (Join-Path $licenses 'darts-clone.md')
# OpenCC 隨附的 RapidJSON 沒有授權檔，授權聲明在標頭檔中；這裡附上同樣的聲明與 MIT 授權全文
Copy-Item (Join-Path $tools 'licenses\rapidjson.txt') (Join-Path $licenses 'rapidjson.txt')
$rapidjsonHeader = Get-Content -Raw (Join-Path $SourceDir 'deps\rapidjson-1.1.0\rapidjson\rapidjson.h')
if (-not $rapidjsonHeader.Contains('Copyright (C) 2015 THL A29 Limited, a Tencent company, and Milo Yip.')) {
    throw 'The RapidJSON copyright notice changed; update tools/opencc/licenses/rapidjson.txt'
}

# 9. 清單
function Get-Role([string] $Path) {
    switch -Regex ($Path) {
        '\.dll$' { 'library' }
        '\.ocd2$' { 'dictionary' }
        '^s2twp?\.json$' { 'config' }
        default { 'license' }
    }
}
# 依路徑的序數排序：字典版本的計算依賴這個順序
[string[]] $paths = @(Get-ChildItem -Recurse -File $stage | ForEach-Object { [IO.Path]::GetRelativePath($stage, $_.FullName) -replace '\\', '/' })
[Array]::Sort($paths, [StringComparer]::Ordinal)
$files = @($paths | ForEach-Object {
        $full = Join-Path $stage $_
        [ordered]@{ path = $_; role = (Get-Role $_); bytes = (Get-Item $full).Length; sha256 = (Get-Sha256 $full) }
    })

$build = [ordered]@{
    architecture   = 'x64'
    configuration  = 'Release'
    generator      = 'Visual Studio 17 2022'
    cxxFlags       = $cxxFlagsTemplate
    cmakeOptions   = @($cmakeOptions | Where-Object { $_ -notin '-G', '-A', 'Visual Studio 17 2022', 'x64' })
    targets        = @('libopencc', 'opencc', 'opencc_dict')
    dictionaries   = 'flattened: segmentation STPhrasesMerged; conversion STFlat then TWFlat (s2tw) or TWPFlat (s2twp)'
}
# 引擎版本：OpenCC 版本加上建置參數的雜湊；字典版本：全部字典與設定檔雜湊的組合
$engineVersion = '{0}+{1}' -f $pin.version, (Get-Sha256OfText ($build | ConvertTo-Json -Depth 5 -Compress)).Substring(0, 12)
$dictionaryLines = ($files | Where-Object { $_.role -in 'dictionary', 'config' } | ForEach-Object { "$($_.path)`t$($_.sha256)`n" }) -join ''
$dictionaryVersion = '{0}+{1}' -f $pin.version, (Get-Sha256OfText $dictionaryLines).Substring(0, 16)

$manifest = [ordered]@{
    schemaVersion     = 1
    opencc            = [ordered]@{ version = $pin.version; tag = $pin.tag; commit = $head; repository = $pin.repository }
    engineVersion     = $engineVersion
    dictionaryVersion = $dictionaryVersion
    library           = 'opencc.dll'
    configs           = [ordered]@{ s2tw = 's2tw.json'; s2twp = 's2twp.json' }
    build             = $build
    toolchain         = [ordered]@{
        visualStudio = $vs.catalog.productDisplayVersion
        msvc         = $msvc
        vcTools      = $vcTools
        windowsSdk   = $windowsSdk
        cmake        = ((& $cmake --version) | Select-Object -First 1) -replace '^cmake version ', ''
        node         = (node --version)
    }
    libraryDependents = $dependents
    libraryExports    = $exports
    files             = $files
}
Write-TextFile (Join-Path $stage 'manifest.json') (($manifest | ConvertTo-Json -Depth 6) + "`n")

# 10. 輸出：清空後複製（只放隨附的檔案）
New-Item -ItemType Directory -Force $OutputDir | Out-Null
Get-ChildItem -Force $OutputDir | Remove-Item -Recurse -Force
Copy-Item -Recurse (Join-Path $stage '*') $OutputDir

$files | ForEach-Object { '{0,10:N0}  {1}  {2}' -f $_.bytes, $_.sha256, $_.path }
'Total {0:N0} bytes in {1} files (plus manifest.json)' -f ($files | ForEach-Object { $_.bytes } | Measure-Object -Sum).Sum, $files.Count
"Engine $engineVersion, dictionaries $dictionaryVersion"
"Dependents: $($dependents -join ', ')"
"Exports: $($exports -join ', ')"
"Output: $OutputDir"
