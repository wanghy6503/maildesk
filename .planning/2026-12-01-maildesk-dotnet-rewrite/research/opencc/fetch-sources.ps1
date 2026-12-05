<#
.SYNOPSIS
把比較需要的上游原始碼與套件下載到 -EvalRoot 底下各自新建的空目錄，並核對釘選的 commit 與 SHA-256。

.DESCRIPTION
下載物一律視為不可信資料：每一份放在自己的空目錄，只解壓與讀取，不在其中執行本存放庫的指令稿。
  src\opencc        官方 OpenCC 原始碼（git clone --depth 1 --branch ver.1.4.2）
  dl-portable       官方 Windows x64 可攜式命令列工具（黃金樣本的來源） → 解壓到 x-portable
  dl-resources      官方資源包（文字字典，用來核對自建的衍生字典） → 解壓到 x-resources
  dl-nuget          OpenCCNET 1.1.0 的 nupkg（記錄內容與大小用；建置時由 NuGet 另外還原） → 解壓到 x-nuget
#>
[CmdletBinding()]
param([Parameter(Mandatory)] [string] $EvalRoot)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression.FileSystem

$pins = @(
    @{ Dir = 'dl-portable'; Extract = 'x-portable'; Name = 'OpenCC-1.4.2-windows-x64-portable.zip'
       Url = 'https://github.com/BYVoid/OpenCC/releases/download/ver.1.4.2/OpenCC-1.4.2-windows-x64-portable.zip'
       Sha256 = 'dab0142ff6401219a5e556cee215323753eeac38752dde4cfddf8035746605f1' }
    @{ Dir = 'dl-resources'; Extract = 'x-resources'; Name = 'opencc-v1.4.2-resources.zip'
       Url = 'https://github.com/BYVoid/OpenCC/releases/download/ver.1.4.2/opencc-v1.4.2-resources.zip'
       Sha256 = '9ea0d303219b34d014d5c116677b5d325043beafb2c8a62ee889ca67f4d054a5' }
    @{ Dir = 'dl-nuget'; Extract = 'x-nuget'; Name = 'openccnet.1.1.0.nupkg'
       Url = 'https://api.nuget.org/v3-flatcontainer/openccnet/1.1.0/openccnet.1.1.0.nupkg'
       Sha256 = '80fef68dc7c987fc3e2ddc23f7805692dac9a7dc830aeebe719944cdd55c0515' }
)

function New-EmptyDir([string] $Path) {
    Remove-Item -Recurse -Force $Path -ErrorAction SilentlyContinue
    New-Item -ItemType Directory -Force $Path | Out-Null
}

New-Item -ItemType Directory -Force $EvalRoot | Out-Null

$src = Join-Path $EvalRoot 'src'
New-EmptyDir $src
git -c advice.detachedHead=false clone --quiet --depth 1 --branch ver.1.4.2 https://github.com/BYVoid/OpenCC.git (Join-Path $src 'opencc')
if ($LASTEXITCODE -ne 0) { throw 'git clone 失敗' }
$commit = (git -C (Join-Path $src 'opencc') rev-parse HEAD).Trim()
if ($commit -ne '025f371dc76b598d77384fbdab90c937471844d8') { throw "ver.1.4.2 指向 $commit，與釘選的 commit 不同" }
"OpenCC ver.1.4.2 @ $commit"

foreach ($p in $pins) {
    $dir = Join-Path $EvalRoot $p.Dir
    New-EmptyDir $dir
    $file = Join-Path $dir $p.Name
    Invoke-WebRequest -Uri $p.Url -OutFile $file
    $hash = (Get-FileHash -Algorithm SHA256 $file).Hash.ToLowerInvariant()
    if ($hash -ne $p.Sha256) { throw "$($p.Name) 的 SHA-256 是 $hash，預期 $($p.Sha256)" }
    $x = Join-Path $EvalRoot $p.Extract
    New-EmptyDir $x
    [IO.Compression.ZipFile]::ExtractToDirectory($file, $x)
    '{0}  {1:N0} bytes  sha256 {2}' -f $p.Name, (Get-Item $file).Length, $hash
}
