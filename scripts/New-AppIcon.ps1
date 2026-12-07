#Requires -Version 7
<#
.SYNOPSIS
    產生 MailDesk 的應用程式圖示（多尺寸 ICO）。

.DESCRIPTION
    以 WPF 向量繪製：強調色的圓角方塊上一個白色的線條信封，與系統匣圖示同一個造型。每個尺寸各自繪製
    （不是把同一張點陣圖縮放），小尺寸的線條才會落在像素上而不模糊。每個尺寸以 PNG 存進 ICO。
    執行檔的圖示、工作列、通知中心與預設郵件程式的圖示都使用這個檔案；改了造型或顏色之後重新執行並提交產生的檔案。

.PARAMETER Output
    ICO 的輸出路徑；預設是桌面程式專案中的應用程式圖示檔。
#>
param(
    [string] $Output = (Join-Path $PSScriptRoot '..\src\MailDesk.Desktop\Assets\MailDesk.ico')
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName PresentationCore, WindowsBase

# 設計系統淺色主題的強調色；圖示不隨主題改變，所以固定使用淺色主題的值
$accent = [System.Windows.Media.Color]::FromRgb(0x22, 0x57, 0xD6)

# Windows 在 100%～400% 縮放下會取用的尺寸；256 是檔案總管的大圖示
$sizes = @(16, 20, 24, 32, 40, 48, 64, 96, 128, 256)

function New-IconImage {
    param([int] $Size)

    $visual = [System.Windows.Media.DrawingVisual]::new()
    $context = $visual.RenderOpen()
    try {
        $background = [System.Windows.Media.SolidColorBrush]::new($accent)
        $corner = $Size * 0.22
        $context.DrawRoundedRectangle($background, $null, [System.Windows.Rect]::new(0, 0, $Size, $Size), $corner, $corner)

        $thickness = [Math]::Max(1, [Math]::Round($Size / 14.0))
        $pen = [System.Windows.Media.Pen]::new([System.Windows.Media.Brushes]::White, $thickness)
        $pen.LineJoin = [System.Windows.Media.PenLineJoin]::Round
        $pen.StartLineCap = [System.Windows.Media.PenLineCap]::Round
        $pen.EndLineCap = [System.Windows.Media.PenLineCap]::Round

        # 外框內縮半個線寬，線條落在像素的中線上，不會被平均到兩個像素
        $half = $thickness / 2
        $left = [Math]::Round($Size * 0.2) + $half
        $right = $Size - [Math]::Round($Size * 0.2) - $half
        $top = [Math]::Round($Size * 0.3) + $half
        $bottom = $Size - [Math]::Round($Size * 0.3) - $half
        $body = [System.Windows.Rect]::new($left, $top, $right - $left, $bottom - $top)
        $radius = [Math]::Max(0.5, $Size * 0.05)
        $context.DrawRoundedRectangle($null, $pen, $body, $radius, $radius)

        # 封口：從左上角與右上角斜到中央偏下
        $flap = [System.Windows.Media.StreamGeometry]::new()
        $line = $flap.Open()
        $line.BeginFigure([System.Windows.Point]::new($body.Left, $body.Top + ($body.Height * 0.08)), $false, $false)
        $line.LineTo([System.Windows.Point]::new($body.Left + ($body.Width / 2), $body.Top + ($body.Height * 0.58)), $true, $true)
        $line.LineTo([System.Windows.Point]::new($body.Right, $body.Top + ($body.Height * 0.08)), $true, $true)
        $line.Close()
        $context.DrawGeometry($null, $pen, $flap)
    }
    finally {
        $context.Close()
    }

    $bitmap = [System.Windows.Media.Imaging.RenderTargetBitmap]::new($Size, $Size, 96, 96, [System.Windows.Media.PixelFormats]::Pbgra32)
    $bitmap.Render($visual)
    $encoder = [System.Windows.Media.Imaging.PngBitmapEncoder]::new()
    $encoder.Frames.Add([System.Windows.Media.Imaging.BitmapFrame]::Create($bitmap))
    $stream = [System.IO.MemoryStream]::new()
    $encoder.Save($stream)
    return , $stream.ToArray()
}

$images = [System.Collections.Generic.List[byte[]]]::new()
foreach ($size in $sizes) {
    $images.Add((New-IconImage -Size $size))
}

# ICO：6 位元組的檔頭、每個尺寸 16 位元組的目錄項目，之後依序是每個尺寸的影像資料
$file = [System.IO.MemoryStream]::new()
$writer = [System.IO.BinaryWriter]::new($file)
$writer.Write([uint16] 0)
$writer.Write([uint16] 1)
$writer.Write([uint16] $sizes.Count)
$offset = 6 + (16 * $sizes.Count)
for ($i = 0; $i -lt $sizes.Count; $i++) {
    # 寬高以一個位元組表示，256 寫成 0
    $dimension = if ($sizes[$i] -ge 256) { 0 } else { $sizes[$i] }
    $writer.Write([byte] $dimension)
    $writer.Write([byte] $dimension)
    $writer.Write([byte] 0)
    $writer.Write([byte] 0)
    $writer.Write([uint16] 1)
    $writer.Write([uint16] 32)
    $writer.Write([uint32] $images[$i].Length)
    $writer.Write([uint32] $offset)
    $offset += $images[$i].Length
}

foreach ($image in $images) {
    $writer.Write($image)
}

$writer.Flush()
$directory = Split-Path -Parent $Output
New-Item -ItemType Directory -Force -Path $directory | Out-Null
[System.IO.File]::WriteAllBytes([System.IO.Path]::GetFullPath($Output), $file.ToArray())
Write-Output "Wrote $($sizes.Count) sizes to $([System.IO.Path]::GetFullPath($Output))"
