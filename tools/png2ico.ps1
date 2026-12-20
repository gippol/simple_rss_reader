<#
.SYNOPSIS
    PNG 画像から複数サイズを含む .ico ファイルを作成する。

.DESCRIPTION
    外部ツール不要（PowerShell と System.Drawing のみ）。
    各サイズを PNG 形式で ICO に埋め込む（Windows Vista 以降で対応）。
    元画像は正方形を推奨（1024x1024 程度）。

.EXAMPLE
    .\tools\png2ico.ps1 -Src icon.png -Out Assets\AppIcon.ico

.EXAMPLE
    .\tools\png2ico.ps1 -Src icon.png -Out Assets\AppIcon.ico -Sizes 16,32,48,256
#>
param(
    [Parameter(Mandatory)] [string]$Src,
    [Parameter(Mandatory)] [string]$Out,
    [int[]]$Sizes = @(16, 24, 32, 48, 256)
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing

$Src = (Resolve-Path $Src).Path
$Out = [System.IO.Path]::GetFullPath($Out)

foreach ($s in $Sizes) {
    if ($s -lt 1 -or $s -gt 256) { throw "サイズは 1〜256 の範囲で指定してください: $s" }
}

$img = [System.Drawing.Image]::FromFile($Src)
try {
    if ($img.Width -ne $img.Height) {
        Write-Warning "元画像が正方形ではありません ($($img.Width)x$($img.Height))。縦横比がゆがみます。"
    }

    $pngs = foreach ($s in $Sizes) {
        $bmp = New-Object System.Drawing.Bitmap $s, $s
        try {
            $g = [System.Drawing.Graphics]::FromImage($bmp)
            $g.InterpolationMode = 'HighQualityBicubic'
            $g.SmoothingMode = 'HighQuality'
            $g.PixelOffsetMode = 'HighQuality'
            $g.DrawImage($img, 0, 0, $s, $s)
            $g.Dispose()

            $ms = New-Object System.IO.MemoryStream
            $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
            , $ms.ToArray()
        }
        finally {
            $bmp.Dispose()
        }
    }
}
finally {
    $img.Dispose()
}

$fs = [System.IO.File]::Create($Out)
$w = New-Object System.IO.BinaryWriter $fs
try {
    # ICONDIR: reserved, type (1 = icon), count
    $w.Write([uint16]0)
    $w.Write([uint16]1)
    $w.Write([uint16]$Sizes.Count)

    # ICONDIRENTRY × count
    $offset = 6 + 16 * $Sizes.Count
    for ($i = 0; $i -lt $Sizes.Count; $i++) {
        $dim = if ($Sizes[$i] -ge 256) { 0 } else { $Sizes[$i] }  # 256 は 0 で表す
        $w.Write([byte]$dim)     # width
        $w.Write([byte]$dim)     # height
        $w.Write([byte]0)        # color count
        $w.Write([byte]0)        # reserved
        $w.Write([uint16]1)      # planes
        $w.Write([uint16]32)     # bit count
        $w.Write([uint32]$pngs[$i].Length)
        $w.Write([uint32]$offset)
        $offset += $pngs[$i].Length
    }

    foreach ($p in $pngs) { $w.Write($p) }
}
finally {
    $w.Close()
}

Write-Host "作成しました: $Out ($($Sizes -join ', ') px)"
