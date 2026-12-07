param([string]$OutDir)
# Atoll icon: a ring of islands (arcs of different length) around a lagoon, on a dark rounded square.
# Drawn at each size separately, so small sizes get thicker lines and fewer gaps.
Add-Type -AssemblyName System.Drawing

function RoundedRect([float]$x, [float]$y, [float]$w, [float]$h, [float]$r) {
    $p = New-Object System.Drawing.Drawing2D.GraphicsPath
    $d = 2 * $r
    $p.AddArc($x, $y, $d, $d, 180, 90)
    $p.AddArc($x + $w - $d, $y, $d, $d, 270, 90)
    $p.AddArc($x + $w - $d, $y + $h - $d, $d, $d, 0, 90)
    $p.AddArc($x, $y + $h - $d, $d, $d, 90, 90)
    $p.CloseFigure()
    return $p
}

function Draw([int]$size) {
    $bmp = New-Object System.Drawing.Bitmap $size, $size, ([System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = 'AntiAlias'
    $g.PixelOffsetMode = 'HighQuality'
    $g.Clear([System.Drawing.Color]::Transparent)
    $s = $size / 256.0

    # Background: dark island-like square with a slight vertical gradient.
    $bg = RoundedRect 0 0 $size $size (56 * $s)
    $rect = New-Object System.Drawing.RectangleF 0, 0, $size, $size
    $brush = New-Object System.Drawing.Drawing2D.LinearGradientBrush $rect, ([System.Drawing.Color]::FromArgb(255, 0x2A, 0x2C, 0x3A)), ([System.Drawing.Color]::FromArgb(255, 0x17, 0x18, 0x20)), 90
    $g.FillPath($brush, $bg)

    $cx = 128 * $s; $cy = 128 * $s
    $ringR = 74 * $s

    # Lagoon: a soft accent disc inside the ring.
    $lr = 54 * $s
    $lagoonRect = New-Object System.Drawing.RectangleF ([float]($cx - $lr)), ([float]($cy - $lr)), ([float](2 * $lr)), ([float](2 * $lr))
    $lagoonBrush = New-Object System.Drawing.Drawing2D.LinearGradientBrush $lagoonRect, ([System.Drawing.Color]::FromArgb(90, 0x8F, 0xA6, 0xFF)), ([System.Drawing.Color]::FromArgb(110, 0x6E, 0xD8, 0xC3)), 45
    $g.FillEllipse($lagoonBrush, $lagoonRect)

    # Islands: arcs with round ends, accent gradient from top-left to bottom-right.
    $width = [Math]::Max(2.6, 30 * $s)
    $penRect = New-Object System.Drawing.RectangleF ([float]($cx - $ringR - $width)), ([float]($cy - $ringR - $width)), ([float](2 * ($ringR + $width))), ([float](2 * ($ringR + $width)))
    $penBrush = New-Object System.Drawing.Drawing2D.LinearGradientBrush $penRect, ([System.Drawing.Color]::FromArgb(255, 0x8F, 0xA6, 0xFF)), ([System.Drawing.Color]::FromArgb(255, 0x6E, 0xD8, 0xC3)), 45
    $pen = New-Object System.Drawing.Pen $penBrush, $width
    $pen.StartCap = 'Round'; $pen.EndCap = 'Round'
    # start angle, sweep (degrees, clockwise from +x); tiny sizes get three islands instead of four
    if ($size -le 24) { $arcs = @(@(-100, 110), @(40, 120), @(190, 85)) }
    else { $arcs = @(@(-100, 88), @(14, 62), @(104, 100), @(232, 18)) }
    foreach ($a in $arcs) {
        $g.DrawArc($pen, [float]($cx - $ringR), [float]($cy - $ringR), [float](2 * $ringR), [float](2 * $ringR), [float]$a[0], [float]$a[1])
    }

    $g.Dispose()
    return $bmp
}

New-Item -ItemType Directory -Force $OutDir | Out-Null
$sizes = 16, 24, 32, 48, 64, 128, 256
$pngs = @()
foreach ($size in $sizes) {
    $bmp = Draw $size
    $file = Join-Path $OutDir "atoll-$size.png"
    $bmp.Save($file, [System.Drawing.Imaging.ImageFormat]::Png)
    $bmp.Dispose()
    $pngs += ,@($size, [IO.File]::ReadAllBytes($file))
}

# .ico with PNG-compressed images (supported since Windows Vista).
$ms = New-Object IO.MemoryStream
$w = New-Object IO.BinaryWriter $ms
$w.Write([UInt16]0); $w.Write([UInt16]1); $w.Write([UInt16]$pngs.Count)
$offset = 6 + 16 * $pngs.Count
foreach ($p in $pngs) {
    $dim = if ($p[0] -ge 256) { 0 } else { $p[0] }
    $w.Write([byte]$dim); $w.Write([byte]$dim); $w.Write([byte]0); $w.Write([byte]0)
    $w.Write([UInt16]1); $w.Write([UInt16]32)
    $w.Write([UInt32]$p[1].Length); $w.Write([UInt32]$offset)
    $offset += $p[1].Length
}
foreach ($p in $pngs) { $w.Write($p[1]) }
$w.Flush()
[IO.File]::WriteAllBytes((Join-Path $OutDir "atoll.ico"), $ms.ToArray())
"ico: $((Get-Item (Join-Path $OutDir 'atoll.ico')).Length) bytes"
