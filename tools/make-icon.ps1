#requires -Version 5.1
<#
    Draws src\WmpDark\Assets\WmpDark.ico: one frame per size, written as PNG inside the
    ICO container (16, 24, 32, 48, 64, 128, 256). The design is the Midnight palette:
    a dark rounded square, an ice-blue disc and a dark play triangle. It is drawn here,
    not traced from artwork, so the file can be rebuilt byte for byte.
#>
param(
    [string]$Out = ""
)

$ErrorActionPreference = "Stop"
Add-Type -AssemblyName System.Drawing

$root = Split-Path -Parent $PSScriptRoot
if ([string]::IsNullOrWhiteSpace($Out)) {
    $Out = Join-Path $root "src\WmpDark\Assets\WmpDark.ico"
}
New-Item -ItemType Directory -Force -Path (Split-Path -Parent $Out) | Out-Null

$sizes = @(16, 24, 32, 48, 64, 128, 256)
$frames = @()

foreach ($size in $sizes) {
    $bitmap = New-Object System.Drawing.Bitmap($size, $size, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bitmap)
    try {
        $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
        $g.Clear([System.Drawing.Color]::Transparent)

        $margin = [Math]::Max(1.0, $size * 0.03)
        $radius = [Math]::Max(2.0, $size * 0.22)
        $rect = New-Object System.Drawing.RectangleF($margin, $margin, ($size - 2 * $margin), ($size - 2 * $margin))
        $path = New-Object System.Drawing.Drawing2D.GraphicsPath
        $d = $radius * 2
        $path.AddArc($rect.X, $rect.Y, $d, $d, 180, 90)
        $path.AddArc(($rect.Right - $d), $rect.Y, $d, $d, 270, 90)
        $path.AddArc(($rect.Right - $d), ($rect.Bottom - $d), $d, $d, 0, 90)
        $path.AddArc($rect.X, ($rect.Bottom - $d), $d, $d, 90, 90)
        $path.CloseFigure()

        $bg = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(255, 18, 20, 25))
        $g.FillPath($bg, $path)
        $bg.Dispose()

        $accent = [System.Drawing.Color]::FromArgb(255, 76, 194, 255)
        $disc = New-Object System.Drawing.SolidBrush($accent)
        $discSize = $size * 0.64
        $discX = ($size - $discSize) / 2
        $g.FillEllipse($disc, $discX, $discX, $discSize, $discSize)
        $disc.Dispose()

        $ink = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(255, 11, 12, 16))
        $tri = New-Object System.Drawing.Drawing2D.GraphicsPath
        $cx = $size * 0.52
        $cy = $size * 0.50
        $h = $size * 0.20
        $w = $size * 0.20
        $tri.AddPolygon(@(
            (New-Object System.Drawing.PointF($cx, ($cy - $h))),
            (New-Object System.Drawing.PointF($cx, ($cy + $h))),
            (New-Object System.Drawing.PointF(($cx + $w * 1.5), $cy))
        ))
        $g.FillPath($ink, $tri)
        $tri.Dispose()
        $ink.Dispose()
    }
    finally {
        $g.Dispose()
    }

    $stream = New-Object System.IO.MemoryStream
    try {
        $bitmap.Save($stream, [System.Drawing.Imaging.ImageFormat]::Png)
        $frames += ,@($size, $stream.ToArray())
    }
    finally {
        $stream.Dispose()
        $bitmap.Dispose()
    }
}

$icon = New-Object System.IO.MemoryStream
$writer = New-Object System.IO.BinaryWriter($icon)
try {
    $writer.Write([uint16]0)          # reserved
    $writer.Write([uint16]1)          # type: icon
    $writer.Write([uint16]$frames.Count)

    $offset = 6 + 16 * $frames.Count
    foreach ($frame in $frames) {
        $size = [int]$frame[0]
        $bytes = [byte[]]$frame[1]
        $dim = if ($size -ge 256) { 0 } else { $size }
        $writer.Write([byte]$dim)
        $writer.Write([byte]$dim)
        $writer.Write([byte]0)        # palette
        $writer.Write([byte]0)        # reserved
        $writer.Write([uint16]1)      # planes
        $writer.Write([uint16]32)     # bits per pixel
        $writer.Write([uint32]$bytes.Length)
        $writer.Write([uint32]$offset)
        $offset += $bytes.Length
    }

    foreach ($frame in $frames) {
        $writer.Write([byte[]]$frame[1])
    }

    $writer.Flush()
    [System.IO.File]::WriteAllBytes($Out, $icon.ToArray())
}
finally {
    $writer.Dispose()
    $icon.Dispose()
}

# Prove the file reads back: every directory entry points at a PNG of the right size.
# System.Drawing.Icon stops at the first PNG frame, so the frames are decoded directly.
$bytes = [System.IO.File]::ReadAllBytes($Out)
$count = [BitConverter]::ToUInt16($bytes, 4)
$decoded = @()
for ($i = 0; $i -lt $count; $i++) {
    $entry = 6 + 16 * $i
    $dim = [int]$bytes[$entry]
    if ($dim -eq 0) { $dim = 256 }
    $length = [BitConverter]::ToUInt32($bytes, $entry + 8)
    $offset = [BitConverter]::ToUInt32($bytes, $entry + 12)
    $png = New-Object System.IO.MemoryStream(, $bytes[$offset..($offset + $length - 1)])
    try {
        $image = [System.Drawing.Image]::FromStream($png)
        $decoded += ($image.Width -eq $dim -and $image.Height -eq $dim)
        $image.Dispose()
    }
    finally {
        $png.Dispose()
    }
}

$hash = (Get-FileHash -LiteralPath $Out -Algorithm SHA256).Hash.ToLowerInvariant()
Write-Host ("icon:   " + $Out)
Write-Host ("sizes:  " + ($sizes -join ", ") + "  frames=" + $count)
Write-Host ("decode: " + (($decoded | Where-Object { $_ }).Count) + "/" + $count + " frames read back")
Write-Host ("bytes:  " + (Get-Item -LiteralPath $Out).Length)
Write-Host ("sha256: " + $hash)
if (($decoded | Where-Object { $_ }).Count -ne $count -or $count -ne $sizes.Count) { exit 1 }
exit 0
