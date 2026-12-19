# Draws the app icon (same design as the tray icon: dark chip, purple stripe, "RE") at several sizes
# and writes a multi-resolution .ico with PNG frames. Run once; the result is committed.
param([string]$Out = "$PSScriptRoot\..\src\RaceEngineer.App\app.ico")

Add-Type -AssemblyName System.Drawing

$sizes = 16, 24, 32, 48, 64, 128, 256
$frames = foreach ($s in $sizes) {
    $bmp = New-Object System.Drawing.Bitmap $s, $s
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = 'AntiAlias'
    $g.TextRenderingHint = 'AntiAliasGridFit'
    $bg = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(0x0E, 0x1A, 0x24))
    $stripe = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(0xB3, 0x6B, 0xFF))
    $g.FillRectangle($bg, 0, 0, $s, $s)
    $g.FillRectangle($stripe, 0, 0, [Math]::Max(2, [int]($s * 6 / 32)), $s)
    $font = New-Object System.Drawing.Font 'Bahnschrift', ([single]($s * 13 / 32)), ([System.Drawing.FontStyle]::Bold), ([System.Drawing.GraphicsUnit]::Pixel)
    $fmt = New-Object System.Drawing.StringFormat
    $fmt.Alignment = 'Center'; $fmt.LineAlignment = 'Center'
    $stripeW = [Math]::Max(2, [int]($s * 6 / 32))
    $rect = New-Object System.Drawing.RectangleF ([single]$stripeW), 0, ([single]($s - $stripeW)), ([single]$s)
    $g.DrawString('RE', $font, [System.Drawing.Brushes]::White, $rect, $fmt)
    $g.Dispose()
    $ms = New-Object System.IO.MemoryStream
    $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
    $bmp.Dispose()
    , $ms.ToArray()
}

$fs = [System.IO.File]::Create((Resolve-Path -LiteralPath (Split-Path $Out)).Path + '\' + (Split-Path $Out -Leaf))
$w = New-Object System.IO.BinaryWriter $fs
$w.Write([uint16]0); $w.Write([uint16]1); $w.Write([uint16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $s = $sizes[$i]; $len = $frames[$i].Length
    $w.Write([byte]($s % 256)); $w.Write([byte]($s % 256))   # 256 is stored as 0
    $w.Write([byte]0); $w.Write([byte]0)
    $w.Write([uint16]1); $w.Write([uint16]32)
    $w.Write([uint32]$len); $w.Write([uint32]$offset)
    $offset += $len
}
foreach ($f in $frames) { $w.Write($f) }
$w.Dispose()
Write-Host "Wrote $Out"
