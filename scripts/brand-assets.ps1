param(
    [int]$Size = 256,
    [int]$ChunkWidth = 120,
    [string]$Output = 'src\WinTune\Branding\BrandAssets.Generated.cs',
    [string]$IconPath = 'assets\WinTune.ico',
    [int[]]$IconSizes = @(16, 24, 32, 48, 64, 128, 256)
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
Set-Location $root
Add-Type -AssemblyName System.Drawing
if ($Size -lt 32) { throw "Size must be at least 32 pixels." }

# The brand mark is drawn from geometry instead of being downscaled from raster artwork.
# The master artwork in assets\WinTune-Icon.png is an illustration: its tile gradients, orbit
# sweep and wrench jaw collapse into an unreadable smudge at the sizes this application
# actually renders (52 px in the main window header) and in the small icon frames. The shipped
# mark is therefore a flat rendition of the same composition - rounded application plate, 2x2
# tile grid, orbit ring, white wrench - in the brand palette, so it stays legible from 16 px up.

function New-RoundedRectPath {
    param([double]$X, [double]$Y, [double]$W, [double]$H, [double]$R)
    $d = $R * 2
    $path = New-Object System.Drawing.Drawing2D.GraphicsPath
    $path.AddArc([single]$X, [single]$Y, [single]$d, [single]$d, 180, 90)
    $path.AddArc([single]($X + $W - $d), [single]$Y, [single]$d, [single]$d, 270, 90)
    $path.AddArc([single]($X + $W - $d), [single]($Y + $H - $d), [single]$d, [single]$d, 0, 90)
    $path.AddArc([single]$X, [single]($Y + $H - $d), [single]$d, [single]$d, 90, 90)
    $path.CloseFigure()
    return $path
}

# Open-end wrench pointing along -Y before it is rotated: a capsule shaft plus a ring head with
# a jaw sector removed from the top of the ring.
function New-WrenchPaths {
    param([double]$RotationDegrees, [double]$CenterX, [double]$CenterY, [double]$Scale)
    $shaft = New-RoundedRectPath -X -0.055 -Y -0.10 -W 0.11 -H 0.38 -R 0.055
    $head = New-Object System.Drawing.Drawing2D.GraphicsPath
    $head.AddArc([single](-0.112), [single](-0.295), [single]0.224, [single]0.224, 297, 306)
    $head.AddArc([single](-0.056), [single](-0.239), [single]0.112, [single]0.112, 243, -306)
    $head.CloseFigure()
    $m = New-Object System.Drawing.Drawing2D.Matrix
    # GDI+ appends matrix operations, so call them in reverse: scaled, then rotated, then translated.
    $m.Translate([single]$CenterX, [single]$CenterY)
    $m.Rotate([single]$RotationDegrees)
    $m.Scale([single]$Scale, [single]$Scale)
    $shaft.Transform($m)
    $head.Transform($m)
    $m.Dispose()
    return @($shaft, $head)
}

# Draws the mark into a surface whose world transform maps 0..1 onto the whole mark.
function Draw-BrandMark {
    param([System.Drawing.Graphics]$Graphics, [switch]$Simplified)
    $g = $Graphics
    $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $g.CompositingQuality = [System.Drawing.Drawing2D.CompositingQuality]::HighQuality
    $g.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality

    $plateBrush = New-Object System.Drawing.Drawing2D.LinearGradientBrush(
        (New-Object System.Drawing.PointF([single]0.08, [single]0.0)),
        (New-Object System.Drawing.PointF([single]0.95, [single]1.0)),
        [System.Drawing.Color]::FromArgb(255, 43, 108, 255),
        [System.Drawing.Color]::FromArgb(255, 7, 30, 92))
    $plate = New-RoundedRectPath -X 0.02 -Y 0.02 -W 0.96 -H 0.96 -R 0.22
    $g.FillPath($plateBrush, $plate)
    $plate.Dispose()
    $plateBrush.Dispose()

    # The orbit ring is dropped below 32 px, where it only adds noise around the wrench.
    if (-not $Simplified) {
        $orbitBrush = New-Object System.Drawing.Drawing2D.LinearGradientBrush(
            (New-Object System.Drawing.PointF([single]0.1, [single]0.35)),
            (New-Object System.Drawing.PointF([single]0.9, [single]0.8)),
            [System.Drawing.Color]::FromArgb(255, 74, 233, 255),
            [System.Drawing.Color]::FromArgb(255, 32, 104, 255))
        $orbitPen = New-Object System.Drawing.Pen($orbitBrush, [single]0.072)
        $g.DrawEllipse($orbitPen, [single]0.115, [single]0.335, [single]0.77, [single]0.44)
        $orbitPen.Dispose()
        $orbitBrush.Dispose()
    }

    $tileBrush = New-Object System.Drawing.Drawing2D.LinearGradientBrush(
        (New-Object System.Drawing.PointF([single]0.26, [single]0.26)),
        (New-Object System.Drawing.PointF([single]0.74, [single]0.74)),
        [System.Drawing.Color]::FromArgb(255, 143, 224, 255),
        [System.Drawing.Color]::FromArgb(255, 33, 116, 245))
    $gap = if ($Simplified) { 0.06 } else { 0.048 }
    $tile = (0.46 - $gap) / 2.0
    foreach ($row in 0, 1) {
        foreach ($column in 0, 1) {
            $x = 0.27 + $column * ($tile + $gap)
            $y = 0.27 + $row * ($tile + $gap)
            $tilePath = New-RoundedRectPath -X $x -Y $y -W $tile -H $tile -R 0.032
            $g.FillPath($tileBrush, $tilePath)
            $tilePath.Dispose()
        }
    }
    $tileBrush.Dispose()

    $wrenchBrush = New-Object System.Drawing.Drawing2D.LinearGradientBrush(
        (New-Object System.Drawing.PointF([single]0.2, [single]0.2)),
        (New-Object System.Drawing.PointF([single]0.85, [single]0.85)),
        [System.Drawing.Color]::White,
        [System.Drawing.Color]::FromArgb(255, 206, 228, 255))
    $wrenchScale = if ($Simplified) { 1.12 } else { 1.0 }
    foreach ($path in (New-WrenchPaths -RotationDegrees 45 -CenterX 0.5 -CenterY 0.52 -Scale $wrenchScale)) {
        $g.FillPath($wrenchBrush, $path)
        $path.Dispose()
    }
    $wrenchBrush.Dispose()
}

# Supersampled render, so plate corners, tile gaps and jaw edges stay smooth at every size.
function New-MarkBitmap {
    param([int]$Size, [switch]$Simplified, [int]$SuperSample = 4)
    $work = $Size * $SuperSample
    $big = New-Object System.Drawing.Bitmap($work, $work, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($big)
    try {
        $g.Clear([System.Drawing.Color]::Transparent)
        $g.ScaleTransform([single]$work, [single]$work)
        Draw-BrandMark -Graphics $g -Simplified:$Simplified
    } finally { $g.Dispose() }

    $final = New-Object System.Drawing.Bitmap($Size, $Size, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $fg = [System.Drawing.Graphics]::FromImage($final)
    try {
        $fg.CompositingMode = [System.Drawing.Drawing2D.CompositingMode]::SourceCopy
        $fg.CompositingQuality = [System.Drawing.Drawing2D.CompositingQuality]::HighQuality
        $fg.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
        $fg.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
        $fg.Clear([System.Drawing.Color]::Transparent)
        $attr = New-Object System.Drawing.Imaging.ImageAttributes
        try {
            $attr.SetWrapMode([System.Drawing.Drawing2D.WrapMode]::TileFlipXY)
            $fg.DrawImage($big, (New-Object System.Drawing.Rectangle(0, 0, $Size, $Size)), 0, 0, $work, $work, [System.Drawing.GraphicsUnit]::Pixel, $attr)
        } finally { $attr.Dispose() }
    } finally { $fg.Dispose() }
    $big.Dispose()
    return $final
}


# 32bpp DIB frame: BITMAPINFOHEADER with the doubled height, bottom-up BGRA data and a fully
# transparent AND mask. Windows renders the classic small icon sizes from this form.
function New-IconDibFrame {
    param([System.Drawing.Bitmap]$Bitmap)
    $w = $Bitmap.Width
    $h = $Bitmap.Height
    $maskStride = [int]([Math]::Floor(($w + 31) / 32) * 4)
    $stream = New-Object System.IO.MemoryStream
    $writer = New-Object System.IO.BinaryWriter($stream)
    try {
        $writer.Write([uint32]40)
        $writer.Write([int32]$w)
        $writer.Write([int32]($h * 2))
        $writer.Write([uint16]1)
        $writer.Write([uint16]32)
        $writer.Write([uint32]0)
        $writer.Write([uint32]($w * 4 * $h))
        $writer.Write([int32]0)
        $writer.Write([int32]0)
        $writer.Write([uint32]0)
        $writer.Write([uint32]0)
        for ($y = $h - 1; $y -ge 0; $y--) {
            for ($x = 0; $x -lt $w; $x++) {
                $pixel = $Bitmap.GetPixel($x, $y)
                $writer.Write([byte]$pixel.B)
                $writer.Write([byte]$pixel.G)
                $writer.Write([byte]$pixel.R)
                $writer.Write([byte]$pixel.A)
            }
        }
        $writer.Write((New-Object byte[] ($maskStride * $h)))
        $writer.Flush()
        return ,$stream.ToArray()
    } finally {
        $writer.Dispose()
        $stream.Dispose()
    }
}

function New-IconPngFrame {
    param([System.Drawing.Bitmap]$Bitmap)
    $stream = New-Object System.IO.MemoryStream
    try {
        $Bitmap.Save($stream, [System.Drawing.Imaging.ImageFormat]::Png)
        return ,$stream.ToArray()
    } finally { $stream.Dispose() }
}

function Write-IconFile {
    param([string]$Path, [object[]]$Frames)
    $stream = New-Object System.IO.MemoryStream
    $writer = New-Object System.IO.BinaryWriter($stream)
    try {
        $writer.Write([uint16]0)
        $writer.Write([uint16]1)
        $writer.Write([uint16]$Frames.Count)
        $offset = 6 + (16 * $Frames.Count)
        foreach ($frame in $Frames) {
            # A 256 px frame is stored as 0 in the directory entry.
            $dimension = if ($frame.Size -ge 256) { 0 } else { $frame.Size }
            $writer.Write([byte]$dimension)
            $writer.Write([byte]$dimension)
            $writer.Write([byte]0)
            $writer.Write([byte]0)
            $writer.Write([uint16]1)
            $writer.Write([uint16]32)
            $writer.Write([uint32]$frame.Bytes.Length)
            $writer.Write([uint32]$offset)
            $offset += $frame.Bytes.Length
        }
        foreach ($frame in $Frames) { $writer.Write([byte[]]$frame.Bytes) }
        $writer.Flush()
        [System.IO.File]::WriteAllBytes($Path, $stream.ToArray())
    } finally {
        $writer.Dispose()
        $stream.Dispose()
    }
}


$outputPath = Join-Path $root $Output
$outputDir = Split-Path -Parent $outputPath
if (-not (Test-Path $outputDir)) { New-Item -ItemType Directory -Path $outputDir | Out-Null }

# Embedded window mark, decoded once by WinTune.Branding.BrandAssets.
$mark = New-MarkBitmap -Size $Size
try {
    $stream = New-Object System.IO.MemoryStream
    try {
        $mark.Save($stream, [System.Drawing.Imaging.ImageFormat]::Png)
        $base64 = [Convert]::ToBase64String($stream.ToArray())
    } finally { $stream.Dispose() }
} finally { $mark.Dispose() }

$chunks = @()
for ($i = 0; $i -lt $base64.Length; $i += $ChunkWidth) {
    $chunks += '"' + $base64.Substring($i, [Math]::Min($ChunkWidth, $base64.Length - $i)) + '"'
}
$literal = [string]::Join(" +`n        ", $chunks)

$content = @"
// <auto-generated>
//     Generated by scripts\brand-assets.ps1 as a $($Size)x$($Size) PNG of the brand mark, base64 encoded.
//     Do not edit by hand: re-run the script to refresh the embedded brand mark.
// </auto-generated>
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace WinTune.Branding;

/// <summary>
/// Brand mark embedded as base64 so the running application never depends on an external image file.
/// </summary>
public static class BrandAssets
{
    /// <summary>Pixel size of the embedded square mark.</summary>
    public const int MarkPixelSize = $Size;

    /// <summary>Frozen, decoded brand mark for XAML use through {x:Static branding:BrandAssets.Mark}.</summary>
    public static ImageSource Mark { get; } = Decode(MarkPngBase64);

    private const string MarkPngBase64 =
        $literal;

    private static ImageSource Decode(string base64)
    {
        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.CreateOptions = BitmapCreateOptions.PreservePixelFormat;
        using (var stream = new MemoryStream(Convert.FromBase64String(base64)))
        {
            image.StreamSource = stream;
            image.EndInit();
        }

        image.Freeze();
        return image;
    }
}
"@

$encoding = New-Object System.Text.UTF8Encoding($false)
[System.IO.File]::WriteAllText($outputPath, $content.Replace("`r`n", "`n"), $encoding)
Write-Host "Embedded the $($Size)x$($Size) brand mark as base64 ($($base64.Length) chars) in $Output" -ForegroundColor Green

# Multi-size icon built from the same mark, so the title bar, taskbar and installer icon match the window.
$frames = @()
foreach ($iconSize in $IconSizes) {
    $simplified = $iconSize -lt 32
    $bitmap = New-MarkBitmap -Size $iconSize -Simplified:$simplified
    try {
        $bytes = if ($iconSize -le 64) { New-IconDibFrame -Bitmap $bitmap } else { New-IconPngFrame -Bitmap $bitmap }
    } finally { $bitmap.Dispose() }
    $frames += [pscustomobject]@{ Size = $iconSize; Bytes = $bytes }
}
Write-IconFile -Path (Join-Path $root $IconPath) -Frames $frames
Write-Host "Wrote $($frames.Count) icon frames ($($IconSizes -join '/') px) to $IconPath" -ForegroundColor Green

