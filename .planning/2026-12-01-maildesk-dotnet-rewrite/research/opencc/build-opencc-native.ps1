<#
.SYNOPSIS
以 Visual Studio 內附的 CMake 與 MSVC 建置官方 OpenCC 的 x64 動態函式庫、命令列工具與 s2tw／s2twp 字典。

.DESCRIPTION
- 原始碼由呼叫者事先放在一個新建的空目錄（git clone --depth 1 --branch <tag>），本指令稿只讀不寫，
  先確認 HEAD 是釘選的 commit 且工作樹乾淨。
- OpenCC 的字典建置規則需要 Python；這台開發機不執行 Python，因此以
  cmake/no-python-provider.cmake 攔截 find_package(Python3)，只建 libopencc、opencc、opencc_dict，
  字典改以 opencc_dict（C++）編譯，兩份衍生字典以 gen-dicts.mjs（Node）產生。
- 以 /utf-8 編譯：原始碼的註解含 UTF-8 中文，在 cp950 的系統上不加此旗標會出現 C4819，
  雙位元組字碼頁甚至可能吞掉註解結尾的換行而改變程式。
- 若提供官方資源包（opencc-v<ver>-resources.zip 解壓後的目錄）與官方可攜包的 share/opencc，
  會逐一比對產生的文字字典與 .ocd2 的 SHA-256。
- 產物放在 -WorkDir 之下：build/（CMake 建置樹）、dict/（字典中間檔）、stage/（可攜的成品與 manifest.json）。

.EXAMPLE
pwsh build-opencc-native.ps1 -SourceDir $env:TEMP\maildesk-opencc-eval\src\opencc `
  -WorkDir $env:TEMP\maildesk-opencc-eval\native `
  -OfficialResourcesDir $env:TEMP\maildesk-opencc-eval\x-resources `
  -OfficialShareDir $env:TEMP\maildesk-opencc-eval\x-portable\share\opencc
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $SourceDir,
    [Parameter(Mandatory)] [string] $WorkDir,
    [string] $ExpectedCommit = '025f371dc76b598d77384fbdab90c937471844d8',  # 標籤 ver.1.4.2
    # 編進 DLL 的 PKGDATADIR 會成為找不到字典時的後備搜尋路徑，選一個只有系統管理員可寫入的位置
    [string] $InstallPrefix = 'C:/Program Files/MailDesk/opencc',
    [ValidateSet('x64', 'ARM64', 'Win32')] [string] $Architecture = 'x64',
    [string] $OfficialResourcesDir,
    [string] $OfficialShareDir,
    # 靜態連結 C/C++ 執行階段（/MT），DLL 不再相依 MSVCP140／VCRUNTIME140，不必隨附或要求安裝 VC++ 可轉散發套件
    [switch] $StaticCrt,
    # 以 /Brepro 編譯與連結，讓同一路徑、同一工具鏈的重複建置產生相同位元組（便於在建置中核對雜湊）
    [switch] $Deterministic
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

function Invoke-Native {
    param([string] $File, [string[]] $Arguments)
    & $File @Arguments
    if ($LASTEXITCODE -ne 0) { throw "$File 結束代碼 $LASTEXITCODE" }
}

$scriptDir = $PSScriptRoot
$SourceDir = (Resolve-Path $SourceDir).Path
New-Item -ItemType Directory -Force $WorkDir | Out-Null
$WorkDir = (Resolve-Path $WorkDir).Path

# 1. 確認原始碼是釘選的版本
$head = (git -C $SourceDir rev-parse HEAD).Trim()
if ($head -ne $ExpectedCommit) { throw "原始碼 HEAD 是 $head，預期 $ExpectedCommit" }
$dirty = git -C $SourceDir status --porcelain
if ($dirty) { throw "原始碼工作樹有變更：`n$dirty" }

# 2. 找到 VS 內附的 CMake 與 dumpbin
$vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
$vsPath = & $vswhere -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
if (-not $vsPath) { throw '找不到含 VC x64 工具的 Visual Studio' }
$cmake = Join-Path $vsPath 'Common7\IDE\CommonExtensions\Microsoft\CMake\CMake\bin\cmake.exe'
$vcToolsVersion = (Get-Content (Join-Path $vsPath 'VC\Auxiliary\Build\Microsoft.VCToolsVersion.default.txt')).Trim()
$dumpbin = Join-Path $vsPath "VC\Tools\MSVC\$vcToolsVersion\bin\Hostx64\x64\dumpbin.exe"

# 3. 設定與建置（不建 Dictionaries 目標）
$buildDir = Join-Path $WorkDir 'build'
$provider = (Join-Path $scriptDir 'cmake\no-python-provider.cmake') -replace '\\', '/'
$cxxFlags = '/DWIN32 /D_WINDOWS /W3 /GR /EHsc /utf-8'
$extra = @()
if ($StaticCrt) {
    # OpenCC 宣告 cmake_minimum_required(3.12)，CMP0091 預設為 OLD，需明確開啟才會採用 CMAKE_MSVC_RUNTIME_LIBRARY
    $extra += '-DCMAKE_POLICY_DEFAULT_CMP0091=NEW', '-DCMAKE_MSVC_RUNTIME_LIBRARY=MultiThreaded'
}
if ($Deterministic) {
    $cxxFlags += ' /Brepro'
    $extra += '-DCMAKE_SHARED_LINKER_FLAGS=/Brepro', '-DCMAKE_EXE_LINKER_FLAGS=/Brepro'
}
Invoke-Native $cmake (@(
    '-S', $SourceDir, '-B', $buildDir,
    '-G', 'Visual Studio 17 2022', '-A', $Architecture,
    "-DCMAKE_PROJECT_TOP_LEVEL_INCLUDES=$provider",
    "-DCMAKE_CXX_FLAGS=$cxxFlags",
    '-DBUILD_SHARED_LIBS=ON', '-DENABLE_GTEST=OFF', '-DENABLE_BENCHMARK=OFF',
    '-DBUILD_OPENCC_JIEBA_PLUGIN=OFF', '-DBUILD_PYTHON=OFF',
    "-DCMAKE_INSTALL_PREFIX=$InstallPrefix"
) + $extra)
Invoke-Native $cmake @('--build', $buildDir, '--config', 'Release', '--target', 'libopencc', 'opencc', 'opencc_dict', '--', '-m', '-v:minimal', '-nologo')

if ($Architecture -ne 'x64') {
    Write-Host "非 x64 架構只建置二進位檔；字典與 x64 相同（.ocd2 依主機位元組序寫出，Windows 各架構皆為小端序）"
    return
}

# 4. 收集二進位檔
$stage = Join-Path $WorkDir 'stage'
$stageBin = Join-Path $stage 'bin'
$stageShare = Join-Path $stage 'share\opencc'
$stageInclude = Join-Path $stage 'include\opencc'
Remove-Item -Recurse -Force $stage -ErrorAction SilentlyContinue
New-Item -ItemType Directory -Force $stageBin, $stageShare, $stageInclude | Out-Null
Copy-Item (Join-Path $buildDir 'src\Release\opencc.dll'), (Join-Path $buildDir 'src\Release\opencc.lib') $stageBin
Copy-Item (Join-Path $buildDir 'src\tools\Release\opencc.exe'), (Join-Path $buildDir 'src\tools\Release\opencc_dict.exe') $stageBin
Copy-Item (Join-Path $SourceDir 'src\opencc.h') $stageInclude

# 5. 字典：原始文字字典以 opencc_dict 編譯；兩份衍生字典以 Node 產生後再編譯
$dictSrc = Join-Path $SourceDir 'data\dictionary'
$dictWork = Join-Path $WorkDir 'dict'
Remove-Item -Recurse -Force $dictWork -ErrorAction SilentlyContinue
New-Item -ItemType Directory -Force $dictWork | Out-Null
$openccDict = Join-Path $stageBin 'opencc_dict.exe'
$openccExe = Join-Path $stageBin 'opencc.exe'
$genDicts = Join-Path $scriptDir 'gen-dicts.mjs'

$rawDicts = @('CJK_Compatibility_Ideographs', 'STCharacters', 'STPhrases', 'TSCharacters', 'TSPhrases',
    'TWPhrases', 'TWVariantsPhrases', 'TWVariants')
foreach ($d in $rawDicts) {
    Invoke-Native $openccDict @('--input', (Join-Path $dictSrc "$d.txt"), '--output', (Join-Path $dictWork "$d.ocd2"), '--from', 'text', '--to', 'ocd2')
}
Invoke-Native node @($genDicts, 'tofu', (Join-Path $dictSrc 'TSCharacters.txt'), (Join-Path $dictWork 'TSCharactersExt.txt'))
Invoke-Native $openccDict @('--input', (Join-Path $dictWork 'TSCharactersExt.txt'), '--output', (Join-Path $dictWork 'TSCharactersExt.ocd2'), '--from', 'text', '--to', 'ocd2')
Invoke-Native node @($genDicts, 'regional',
    '--opencc', $openccExe,
    '--config', (Join-Path $SourceDir 'data\config\t2s.json'),
    '--dict-dir', $dictWork,
    '--output', (Join-Path $dictWork 'STPhrases_GeneratedFromRegionalPhrases.txt'),
    '--input', ((Join-Path $dictSrc 'HKPhrases.txt') -replace '\\', '/'),
    '--input', ((Join-Path $dictSrc 'TWPhrases.txt') -replace '\\', '/'))
Invoke-Native $openccDict @('--input', (Join-Path $dictWork 'STPhrases_GeneratedFromRegionalPhrases.txt'), '--output', (Join-Path $dictWork 'STPhrases_GeneratedFromRegionalPhrases.ocd2'), '--from', 'text', '--to', 'ocd2')

# s2tw 與 s2twp 用到的字典與設定檔
$runtimeDicts = @('CJK_Compatibility_Ideographs', 'STPhrases', 'STPhrases_GeneratedFromRegionalPhrases', 'STCharacters',
    'TWPhrases', 'TWVariantsPhrases', 'TWVariants')
foreach ($d in $runtimeDicts) { Copy-Item (Join-Path $dictWork "$d.ocd2") $stageShare }
foreach ($c in 's2tw.json', 's2twp.json') { Copy-Item (Join-Path $SourceDir "data\config\$c") $stageShare }

# 6. 與官方產物比對
$verification = [ordered]@{}
if ($OfficialResourcesDir) {
    # 官方資源包的文字字典去掉了註解標頭，因此比對「非註解、非空白行」的集合
    function Get-DictEntries([string] $Path) {
        (Get-Content -Encoding utf8 $Path | Where-Object { $_ -and -not $_.StartsWith('#') } | Sort-Object -CaseSensitive) -join "`n"
    }
    foreach ($t in 'TSCharactersExt.txt', 'STPhrases_GeneratedFromRegionalPhrases.txt') {
        $verification["text-entries:$t"] = ((Get-DictEntries (Join-Path $dictWork $t)) -ceq (Get-DictEntries (Join-Path $OfficialResourcesDir $t)))
    }
}
if ($OfficialShareDir) {
    foreach ($d in $runtimeDicts + @('TSCharacters', 'TSPhrases', 'TSCharactersExt')) {
        $mine = (Get-FileHash (Join-Path $dictWork "$d.ocd2")).Hash
        $theirs = (Get-FileHash (Join-Path $OfficialShareDir "$d.ocd2")).Hash
        $verification["ocd2:$d"] = ($mine -eq $theirs)
    }
    # 官方可攜包的設定檔是 CRLF 行尾，內容相同
    foreach ($c in 's2tw.json', 's2twp.json') {
        $mine = (Get-Content -Raw (Join-Path $stageShare $c)) -replace "`r", ''
        $theirs = (Get-Content -Raw (Join-Path $OfficialShareDir $c)) -replace "`r", ''
        $verification["config-ignoring-crlf:$c"] = ($mine -ceq $theirs)
    }
}

# 7. manifest：版本、建置參數、檔案大小與雜湊、相依的 DLL、C API 匯出
$files = Get-ChildItem -Recurse -File $stage | Sort-Object FullName | ForEach-Object {
    [ordered]@{
        path   = [IO.Path]::GetRelativePath($stage, $_.FullName) -replace '\\', '/'
        bytes  = $_.Length
        sha256 = (Get-FileHash $_.FullName).Hash.ToLowerInvariant()
    }
}
$dependents = (& $dumpbin /nologo /dependents (Join-Path $stageBin 'opencc.dll')) |
    Where-Object { $_ -match '^\s+\S+\.dll\s*$' } | ForEach-Object { $_.Trim() }
$exports = (& $dumpbin /nologo /exports (Join-Path $stageBin 'opencc.dll')) |
    Where-Object { $_ -match '\s(opencc_\w+)\s*$' } | ForEach-Object { $Matches[1] }
$manifest = [ordered]@{
    opencc         = [ordered]@{ tag = 'ver.1.4.2'; commit = $head; source = 'https://github.com/BYVoid/OpenCC' }
    toolchain      = [ordered]@{ visualStudio = $vsPath; vcTools = $vcToolsVersion; cmake = ((& $cmake --version) | Select-Object -First 1); node = (node --version) }
    cmakeOptions   = @('-G "Visual Studio 17 2022"', "-A $Architecture", "CMAKE_CXX_FLAGS=$cxxFlags", 'BUILD_SHARED_LIBS=ON', 'ENABLE_GTEST=OFF', 'BUILD_OPENCC_JIEBA_PLUGIN=OFF', "CMAKE_INSTALL_PREFIX=$InstallPrefix", $(if ($StaticCrt) { 'Release (/MT /O2)' } else { 'Release (/MD /O2)' })) + $extra
    dllDependents  = $dependents
    cApiExports    = $exports
    files          = $files
    verification   = $verification
}
$manifest | ConvertTo-Json -Depth 5 | Set-Content -Encoding utf8NoBOM (Join-Path $stage 'manifest.json')

$files | ForEach-Object { '{0,10:N0}  {1}  {2}' -f $_.bytes, $_.sha256.Substring(0, 16), $_.path }
"相依 DLL：$($dependents -join ', ')"
"C API 匯出：$($exports -join ', ')"
$verification.GetEnumerator() | ForEach-Object { '{0,-60} {1}' -f $_.Key, ($(if ($_.Value) { '相同' } else { '不同' })) }
