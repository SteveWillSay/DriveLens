# Draws the DriveLens app icon (a three-segment usage ring on a slate tile) at every size
# Windows asks for, and packs the results into src\DriveLens\Assets\app.ico.
param(
    [string]$OutFile = (Join-Path $PSScriptRoot '..\src\DriveLens\Assets\app.ico')
)

Add-Type -AssemblyName System.Drawing

function New-IconPng([int]$S) {
    $bmp = New-Object System.Drawing.Bitmap $S, $S, ([System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $g.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
    $g.Clear([System.Drawing.Color]::Transparent)
    $k = $S / 256.0

    # Slate tile with rounded corners
    $inset = [single](8 * $k)
    $w = [single]($S - 2 * $inset)
    $d = [single](2 * 58 * $k)
    $tile = New-Object System.Drawing.Drawing2D.GraphicsPath
    $tile.AddArc($inset, $inset, $d, $d, 180, 90)
    $tile.AddArc($inset + $w - $d, $inset, $d, $d, 270, 90)
    $tile.AddArc($inset + $w - $d, $inset + $w - $d, $d, $d, 0, 90)
    $tile.AddArc($inset, $inset + $w - $d, $d, $d, 90, 90)
    $tile.CloseFigure()
    $bounds = New-Object System.Drawing.RectangleF 0, 0, $S, $S
    $top = [System.Drawing.Color]::FromArgb(255, 0x2C, 0x35, 0x41)
    $bottom = [System.Drawing.Color]::FromArgb(255, 0x17, 0x1B, 0x21)
    $fill = New-Object System.Drawing.Drawing2D.LinearGradientBrush $bounds, $top, $bottom, 90.0
    $g.FillPath($fill, $tile)

    # Usage ring. Small sizes get a chunkier ring and wider gaps so it still reads.
    $small = $S -le 24
    $radius = $(if ($small) { 60 } else { 64 }) * $k
    $stroke = $(if ($small) { 40 } else { 30 }) * $k
    $gap = $(if ($small) { 30 } else { 15 })
    $usable = 360 - 3 * $gap
    $segments = @(
        @{ Share = 0.44; Color = [System.Drawing.Color]::FromArgb(255, 0x5E, 0x97, 0xD6) },
        @{ Share = 0.28; Color = [System.Drawing.Color]::FromArgb(255, 0xE0, 0xA2, 0x3B) },
        @{ Share = 0.28; Color = [System.Drawing.Color]::FromArgb(255, 0xE5, 0x63, 0x3C) }
    )
    $center = $S / 2.0
    $box = New-Object System.Drawing.RectangleF ([single]($center - $radius)), ([single]($center - $radius)), ([single](2 * $radius)), ([single](2 * $radius))
    $angle = $gap / 2.0          # measured clockwise from 12 o'clock
    foreach ($segment in $segments) {
        $sweep = $usable * $segment.Share
        $pen = New-Object System.Drawing.Pen $segment.Color, ([single]$stroke)
        $g.DrawArc($pen, $box, [single]($angle - 90), [single]$sweep)
        $pen.Dispose()
        $angle += $sweep + $gap
    }

    $g.Dispose()
    $stream = New-Object System.IO.MemoryStream
    $bmp.Save($stream, [System.Drawing.Imaging.ImageFormat]::Png)
    $bmp.Dispose()
    return ,$stream.ToArray()
}

$sizes = 16, 20, 24, 32, 40, 48, 64, 128, 256
$images = foreach ($size in $sizes) { ,(New-IconPng $size) }

$dir = Split-Path -Parent $OutFile
if (-not (Test-Path $dir)) { New-Item -ItemType Directory -Force $dir | Out-Null }

$out = New-Object System.IO.MemoryStream
$writer = New-Object System.IO.BinaryWriter $out
$writer.Write([uint16]0)                 # reserved
$writer.Write([uint16]1)                 # type: icon
$writer.Write([uint16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $dimension = $(if ($sizes[$i] -ge 256) { 0 } else { $sizes[$i] })
    $writer.Write([byte]$dimension)      # width  (0 means 256)
    $writer.Write([byte]$dimension)      # height
    $writer.Write([byte]0)               # palette size
    $writer.Write([byte]0)               # reserved
    $writer.Write([uint16]1)             # colour planes
    $writer.Write([uint16]32)            # bits per pixel
    $writer.Write([uint32]$images[$i].Length)
    $writer.Write([uint32]$offset)
    $offset += $images[$i].Length
}
foreach ($image in $images) { $writer.Write($image) }
$writer.Flush()
[System.IO.File]::WriteAllBytes($OutFile, $out.ToArray())
"Wrote $OutFile ($($out.Length) bytes, $($sizes.Count) sizes)"
