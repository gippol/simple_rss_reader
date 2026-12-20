<#
.SYNOPSIS
    1枚の正方形 PNG から、アプリで使うアイコン画像一式を生成する。

.DESCRIPTION
    Package.appxmanifest / RssReader.csproj が参照している Assets 内の PNG と、
    タイトルバー・exe 用の AppIcon.ico を、同じファイル名・同じサイズで上書き生成する。
    横長の画像（ワイドタイル・スプラッシュ）は、アイコンを中央に置いて左右を透過にする。
    外部ツール不要（PowerShell と System.Drawing のみ）。

.EXAMPLE
    .\tools\make-icons.ps1
    # tools\app.png から Assets\ 以下を生成

.EXAMPLE
    .\tools\make-icons.ps1 -Src other.png -OutDir out
#>
param(
    [string]$Src = (Join-Path $PSScriptRoot 'app.png'),
    [string]$OutDir = (Join-Path $PSScriptRoot '..\Assets')
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing

$Src = (Resolve-Path $Src).Path
New-Item -ItemType Directory -Force $OutDir | Out-Null
$OutDir = (Resolve-Path $OutDir).Path

# 生成する画像: ファイル名, 幅, 高さ, アイコンの高さ（キャンバスの高さに対する割合）
$targets = @(
    @{ Name = 'Square44x44Logo.scale-200.png';                          W = 88;   H = 88;  Ratio = 1.0 }
    @{ Name = 'Square44x44Logo.targetsize-24_altform-unplated.png';     W = 24;   H = 24;  Ratio = 1.0 }
    @{ Name = 'Square44x44Logo.targetsize-48_altform-lightunplated.png'; W = 48;  H = 48;  Ratio = 1.0 }
    @{ Name = 'Square150x150Logo.scale-200.png';                        W = 300;  H = 300; Ratio = 1.0 }
    @{ Name = 'LockScreenLogo.scale-200.png';                           W = 48;   H = 48;  Ratio = 1.0 }
    @{ Name = 'StoreLogo.png';                                          W = 50;   H = 50;  Ratio = 1.0 }
    @{ Name = 'Wide310x150Logo.scale-200.png';                          W = 620;  H = 300; Ratio = 0.8 }
    @{ Name = 'SplashScreen.scale-200.png';                             W = 1240; H = 600; Ratio = 0.5 }
)

$img = [System.Drawing.Image]::FromFile($Src)
try {
    if ($img.Width -ne $img.Height) {
        Write-Warning "元画像が正方形ではありません ($($img.Width)x$($img.Height))。縦横比がゆがみます。"
    }
    if ($img.Width -lt 512) {
        Write-Warning "元画像が小さいため ($($img.Width)px)、大きいサイズの画像がぼやける可能性があります。"
    }

    foreach ($t in $targets) {
        $bmp = New-Object System.Drawing.Bitmap $t.W, $t.H
        try {
            $g = [System.Drawing.Graphics]::FromImage($bmp)
            $g.InterpolationMode = 'HighQualityBicubic'
            $g.SmoothingMode = 'HighQuality'
            $g.PixelOffsetMode = 'HighQuality'
            $g.Clear([System.Drawing.Color]::Transparent)

            $size = [int][Math]::Round($t.H * $t.Ratio)
            $x = [int](($t.W - $size) / 2)
            $y = [int](($t.H - $size) / 2)
            $g.DrawImage($img, $x, $y, $size, $size)
            $g.Dispose()

            $path = Join-Path $OutDir $t.Name
            $bmp.Save($path, [System.Drawing.Imaging.ImageFormat]::Png)
            Write-Host "  $($t.Name) ($($t.W)x$($t.H))"
        }
        finally {
            $bmp.Dispose()
        }
    }
}
finally {
    $img.Dispose()
}

& (Join-Path $PSScriptRoot 'png2ico.ps1') -Src $Src -Out (Join-Path $OutDir 'AppIcon.ico')

Write-Host ''
Write-Host "完了: $OutDir"
Write-Host 'タスクバー等に反映するには、アプリをアンインストールしてから再配置してください。'
