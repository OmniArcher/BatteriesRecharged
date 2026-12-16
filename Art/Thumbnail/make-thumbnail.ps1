# Draws the empty battery slot icon (same rectangles as BatterySlotIconPatch.DrawBatteryIcon) and the mod thumbnail.
$ErrorActionPreference = "Stop"
Add-Type -AssemblyName System.Drawing

function New-Canvas([int]$size) {
    $bmp = New-Object System.Drawing.Bitmap($size, $size, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = "AntiAlias"
    $g.TextRenderingHint = "AntiAliasGridFit"
    return $bmp, $g
}

# Rectangle in the icon's 64x64 grid, inclusive corners, y counted from the bottom (Unity).
function Add-Rect($g, [float]$ox, [float]$oy, [float]$s, [int]$x0, [int]$y0, [int]$x1, [int]$y1, $color) {
    $brush = New-Object System.Drawing.SolidBrush($color)
    $g.FillRectangle($brush, $ox + $x0 * $s, $oy + (63 - $y1) * $s, ($x1 - $x0 + 1) * $s, ($y1 - $y0 + 1) * $s)
    $brush.Dispose()
}

function Add-Icon($g, [float]$ox, [float]$oy, [float]$s, $line, $fill) {
    # The edges don't overlap here: overlapping see-through rectangles would show darker corners.
    Add-Rect $g $ox $oy $s 8 20 52 22 $line     # bottom edge
    Add-Rect $g $ox $oy $s 8 42 52 44 $line     # top edge
    Add-Rect $g $ox $oy $s 8 23 10 41 $line     # left edge
    Add-Rect $g $ox $oy $s 50 23 52 41 $line    # right edge
    Add-Rect $g $ox $oy $s 53 27 57 37 $line    # terminal nub
    Add-Rect $g $ox $oy $s 13 25 28 39 $fill    # charge
}

function Color($a, $r, $gr, $b) { [System.Drawing.Color]::FromArgb($a, $r, $gr, $b) }

# 1. The icon as the game shows it: white on transparent, 8x size.
$bmp, $g = New-Canvas 512
$g.SmoothingMode = "None"
Add-Icon $g 0 0 8 (Color 140 255 255 255) (Color 64 255 255 255)
$bmp.Save("$PSScriptRoot\battery-slot-icon.png"); $g.Dispose(); $bmp.Dispose()

# 2. The thumbnail: the icon in an inventory slot, charge in green, the name below.
$bmp, $g = New-Canvas 512
$area = New-Object System.Drawing.Rectangle(0, 0, 512, 512)
$back = New-Object System.Drawing.Drawing2D.LinearGradientBrush($area, (Color 255 38 42 42), (Color 255 12 14 14), 90.0)
$g.FillRectangle($back, $area)

$slot = New-Object System.Drawing.Rectangle(52, 40, 408, 272)
$g.FillRectangle((New-Object System.Drawing.SolidBrush((Color 255 20 22 22))), $slot)
$hatch = New-Object System.Drawing.Pen((Color 14 255 255 255), 2)
$g.SetClip($slot)
for ($x = -272; $x -lt 512; $x += 16) { $g.DrawLine($hatch, $x, 312, $x + 272, 40) }
$g.ResetClip()
$g.DrawRectangle((New-Object System.Drawing.Pen((Color 255 92 100 98), 2)), $slot)

# Icon centre in its own grid: x 33, y 31.5 from the top.
$s = 7.0
$g.SmoothingMode = "None"   # hard edges: no seam where the nub meets the body
Add-Icon $g (256 - 33 * $s) (176 - 31.5 * $s) $s (Color 215 235 238 232) (Color 255 143 214 74)

$center = New-Object System.Drawing.StringFormat
$center.Alignment = "Center"
$big = New-Object System.Drawing.Font("Bahnschrift", 58, [System.Drawing.FontStyle]::Bold, [System.Drawing.GraphicsUnit]::Pixel)
$g.DrawString("BATTERIES", $big, (New-Object System.Drawing.SolidBrush((Color 255 232 234 228))), 256, 328, $center)
$g.DrawString("RECHARGED", $big, (New-Object System.Drawing.SolidBrush((Color 255 143 214 74))), 256, 390, $center)
$small = New-Object System.Drawing.Font("Bahnschrift", 22, [System.Drawing.FontStyle]::Regular, [System.Drawing.GraphicsUnit]::Pixel)
$g.DrawString("SPT 4.1  $([char]0xB7)  POWER YOUR GEAR", $small, (New-Object System.Drawing.SolidBrush((Color 255 142 150 146))), 256, 466, $center)
$bmp.Save("$PSScriptRoot\thumbnail.png"); $g.Dispose(); $bmp.Dispose()
Get-ChildItem $PSScriptRoot\*.png | ForEach-Object { "$($_.Name) $($_.Length) bytes" }
