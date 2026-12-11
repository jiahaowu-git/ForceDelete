<#
.SYNOPSIS
    Draws the ForceDelete app icon and writes assets\icon.ico
    (16/24/32/48/64/128/256), assets\icon.png (256) and assets\icon-preview.png.

.DESCRIPTION
    The mark: a stencil E with its bottom stroke removed - what is left is an
    F (Force). The removed stroke is shown displaced and tilted, so the icon
    literally depicts "force delete": delete one stroke and E becomes F.

    The icon is the app-icon tile from the logo sheet: a vermilion rounded
    square, white F, ink-coloured deleted stroke. It is drawn from vector
    geometry and supersampled 4x, so every size is rendered from the same
    source instead of being scaled from one bitmap.

    ASCII-only on purpose: PowerShell 5.1 reads .ps1 files without a BOM as
    ANSI, which would corrupt non-ASCII characters.
#>
param(
    [string]$OutDir = (Join-Path $PSScriptRoot '..\assets')
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing

$sizes = @(16, 24, 32, 48, 64, 128, 256)

# Mark geometry, expressed in the mark's own 256 x 256 box.
$stem = @{ x = 40; y = 28; w = 54; h = 184 }
$topBar = @{ x = 102; y = 28; w = 110; h = 44 }
$midBar = @{ x = 102; y = 98; w = 84; h = 44 }
$cutBar = @{ x = 102; y = 168; w = 110; h = 44; dx = 20; dy = 20; angle = -8 }
$cornerRadius = 6

# How the mark sits inside the tile (the tile fills the whole icon box).
$tileRadiusRatio = 28.0 / 120.0
$markScale = 84.0 / 120.0
$markOffset = 18.0 / 120.0

function New-RoundedRectPath([single]$x, [single]$y, [single]$w, [single]$h, [single]$r) {
    $path = [System.Drawing.Drawing2D.GraphicsPath]::new()
    $d = $r * 2
    $path.AddArc($x, $y, $d, $d, 180, 90)
    $path.AddArc($x + $w - $d, $y, $d, $d, 270, 90)
    $path.AddArc($x + $w - $d, $y + $h - $d, $d, $d, 0, 90)
    $path.AddArc($x, $y + $h - $d, $d, $d, 90, 90)
    $path.CloseFigure()
    return $path
}

function New-IconBitmap([int]$size) {
    $big = [single]($size * 4)
    $canvas = [System.Drawing.Bitmap]::new([int]$big, [int]$big, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($canvas)
    $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $g.Clear([System.Drawing.Color]::Transparent)

    $tileBrush = [System.Drawing.SolidBrush]::new([System.Drawing.Color]::FromArgb(255, 255, 75, 31))
    $whiteBrush = [System.Drawing.SolidBrush]::new([System.Drawing.Color]::White)
    $inkBrush = [System.Drawing.SolidBrush]::new([System.Drawing.Color]::FromArgb(255, 17, 17, 16))

    $tile = New-RoundedRectPath 0 0 $big $big ([single]($tileRadiusRatio * $big))
    $g.FillPath($tileBrush, $tile)
    $tile.Dispose()

    # Mark coordinates -> canvas coordinates.
    $unit = [single]($markScale * $big / 256.0)
    $origin = [single]($markOffset * $big)
    $radius = [single]($cornerRadius * $unit)

    foreach ($part in @($stem, $topBar, $midBar)) {
        $path = New-RoundedRectPath ($origin + $part.x * $unit) ($origin + $part.y * $unit) `
            ($part.w * $unit) ($part.h * $unit) $radius
        $g.FillPath($whiteBrush, $path)
        $path.Dispose()
    }

    # The deleted stroke: shift it, then tilt it about its own centre.
    $centreX = $origin + ($cutBar.x + $cutBar.w / 2.0 + $cutBar.dx) * $unit
    $centreY = $origin + ($cutBar.y + $cutBar.h / 2.0 + $cutBar.dy) * $unit
    $g.TranslateTransform($centreX, $centreY)
    $g.RotateTransform([single]$cutBar.angle)
    $path = New-RoundedRectPath ([single](-$cutBar.w * $unit / 2.0)) ([single](-$cutBar.h * $unit / 2.0)) `
        ($cutBar.w * $unit) ($cutBar.h * $unit) $radius
    $g.FillPath($inkBrush, $path)
    $path.Dispose()
    $g.ResetTransform()

    $g.Dispose()
    $tileBrush.Dispose(); $whiteBrush.Dispose(); $inkBrush.Dispose()

    $result = [System.Drawing.Bitmap]::new($size, $size, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $scaler = [System.Drawing.Graphics]::FromImage($result)
    $scaler.CompositingMode = [System.Drawing.Drawing2D.CompositingMode]::SourceCopy
    $scaler.CompositingQuality = [System.Drawing.Drawing2D.CompositingQuality]::HighQuality
    $scaler.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
    $scaler.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
    $scaler.DrawImage($canvas, [System.Drawing.Rectangle]::new(0, 0, $size, $size))
    $scaler.Dispose()
    $canvas.Dispose()
    return $result
}

New-Item -ItemType Directory -Force -Path $OutDir | Out-Null
$icoPath = Join-Path $OutDir 'icon.ico'
$pngPath = Join-Path $OutDir 'icon.png'
$previewPath = Join-Path $OutDir 'icon-preview.png'

# Render every size and keep the PNG bytes for the .ico frames.
$frames = [System.Collections.ArrayList]::new()
foreach ($size in $sizes) {
    $bitmap = New-IconBitmap $size
    $stream = [System.IO.MemoryStream]::new()
    $bitmap.Save($stream, [System.Drawing.Imaging.ImageFormat]::Png)
    [void]$frames.Add($stream.ToArray())
    $stream.Dispose()
    if ($size -eq 256) { $bitmap.Save($pngPath, [System.Drawing.Imaging.ImageFormat]::Png) }
    $bitmap.Dispose()
}

# ICO container: 6-byte header, 16-byte directory entry per frame, then the frames.
$file = [System.IO.File]::Create($icoPath)
$writer = [System.IO.BinaryWriter]::new($file)
$writer.Write([uint16]0)                  # reserved
$writer.Write([uint16]1)                  # type: icon
$writer.Write([uint16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $dimension = [byte]$(if ($sizes[$i] -ge 256) { 0 } else { $sizes[$i] })   # 0 means 256
    $writer.Write($dimension)
    $writer.Write($dimension)
    $writer.Write([byte]0)                # palette size
    $writer.Write([byte]0)                # reserved
    $writer.Write([uint16]1)              # colour planes
    $writer.Write([uint16]32)             # bits per pixel
    $writer.Write([uint32]$frames[$i].Length)
    $writer.Write([uint32]$offset)
    $offset += $frames[$i].Length
}
foreach ($frame in $frames) { $writer.Write($frame) }
$writer.Close()
$file.Close()

# Preview sheet: every size on a light and a dark background, small sizes enlarged
# with nearest-neighbour so the real pixels are visible.
$cell = 150
$sheet = [System.Drawing.Bitmap]::new(($sizes.Count * $cell), (2 * $cell + 60),
    [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
$g = [System.Drawing.Graphics]::FromImage($sheet)
$g.Clear([System.Drawing.Color]::FromArgb(255, 245, 245, 245))
$g.FillRectangle([System.Drawing.SolidBrush]::new([System.Drawing.Color]::White), 0, 0, $sheet.Width, $cell)
$g.FillRectangle([System.Drawing.SolidBrush]::new([System.Drawing.Color]::FromArgb(255, 32, 32, 32)),
    0, $cell, $sheet.Width, $cell)
$font = [System.Drawing.Font]::new('Consolas', 11)
$labelBrush = [System.Drawing.SolidBrush]::new([System.Drawing.Color]::Black)

for ($i = 0; $i -lt $sizes.Count; $i++) {
    $size = $sizes[$i]
    $bitmap = New-IconBitmap $size
    $mode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
    if ($size -le 64) { $mode = [System.Drawing.Drawing2D.InterpolationMode]::NearestNeighbor }
    $g.InterpolationMode = $mode
    $g.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
    for ($row = 0; $row -lt 2; $row++) {
        $target = [System.Drawing.Rectangle]::new(($i * $cell + 11), ($row * $cell + 11), 128, 128)
        $g.DrawImage($bitmap, $target)
    }
    $g.DrawString(("$size px"), $font, $labelBrush, [single]($i * $cell + 55), [single](2 * $cell + 20))
    $bitmap.Dispose()
}
$g.Dispose()
$sheet.Save($previewPath, [System.Drawing.Imaging.ImageFormat]::Png)
$sheet.Dispose()

Write-Host "Wrote $icoPath ($((Get-Item $icoPath).Length) bytes)"
Write-Host "Wrote $pngPath"
Write-Host "Wrote $previewPath"
