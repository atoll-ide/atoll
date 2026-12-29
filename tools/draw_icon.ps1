param([Parameter(Mandatory = $true)][string]$OutDir)
# Atoll icon: a ring of islands around a lagoon, on a dark rounded square.
# The drawing is SVG; Chrome or Edge (headless) renders it at 2048 px and it is scaled down from there.
# Output: atoll.svg, atoll-<size>.png, atoll.ico and atoll-avatar.png (no rounded corners: GitHub cuts its own).
Add-Type -AssemblyName System.Drawing
$ErrorActionPreference = 'Stop'

function Format-Number([double]$n) { return $n.ToString('0.##', [Globalization.CultureInfo]::InvariantCulture) }

# An arc of the ring: start and sweep in degrees, clockwise from +x.
function Get-Arc([double]$start, [double]$sweep, [double]$r) {
    $a = $start * [Math]::PI / 180; $b = ($start + $sweep) * [Math]::PI / 180
    $large = if ($sweep -gt 180) { 1 } else { 0 }
    $x1 = Format-Number (512 + $r * [Math]::Cos($a)); $y1 = Format-Number (512 + $r * [Math]::Sin($a))
    $x2 = Format-Number (512 + $r * [Math]::Cos($b)); $y2 = Format-Number (512 + $r * [Math]::Sin($b))
    return "M$x1 ${y1}A$r $r 0 $large 1 $x2 $y2"
}

# corner: radius of the background; small: three thicker islands without fine detail, for 16-24 px.
function Get-Svg([int]$corner, [bool]$small) {
    if ($small) {
        $r = 316; $width = 148; $lagoon = 176
        # The round ends take asin(width / 2 / r) on each side, the rest of the step between arcs is the gap.
        $arcs = @(@(-100, 92), @(32, 66), @(138, 82))
    } else {
        $r = 304; $width = 120; $lagoon = 206
        $arcs = @(@(-100, 96), @(26, 52), @(108, 80), @(218, 12))
    }
    $d = ($arcs | ForEach-Object { Get-Arc $_[0] $_[1] $r }) -join ''
    $edge = ''
    if ($corner -gt 0 -and -not $small) {
        $edge = "<rect x=`"3`" y=`"3`" width=`"1018`" height=`"1018`" rx=`"$($corner - 3)`" fill=`"none`" stroke=`"url(#edge)`" stroke-width=`"6`"/>"
    }
    $shadow = if ($small) { '' } else { ' filter="url(#shadow)"' }
    return @"
<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 1024 1024" width="1024" height="1024">
  <defs>
    <linearGradient id="back" x1="0" y1="0" x2="0" y2="1"><stop offset="0" stop-color="#2E3042"/><stop offset="1" stop-color="#14151D"/></linearGradient>
    <linearGradient id="edge" x1="0" y1="0" x2="0" y2="1"><stop offset="0" stop-color="#fff" stop-opacity=".16"/><stop offset=".5" stop-color="#fff" stop-opacity=".03"/></linearGradient>
    <linearGradient id="land" gradientUnits="userSpaceOnUse" x1="250" y1="250" x2="774" y2="774"><stop offset="0" stop-color="#8FA6FF"/><stop offset="1" stop-color="#6ED8C3"/></linearGradient>
    <radialGradient id="water" gradientUnits="userSpaceOnUse" cx="512" cy="512" r="$lagoon"><stop offset="0" stop-color="#2F4478"/><stop offset=".65" stop-color="#37598A"/><stop offset="1" stop-color="#4A84A0"/></radialGradient>
    <filter id="shadow" x="-20%" y="-20%" width="140%" height="140%"><feDropShadow dx="0" dy="14" stdDeviation="18" flood-color="#07080C" flood-opacity=".5"/></filter>
  </defs>
  <rect width="1024" height="1024" rx="$corner" fill="url(#back)"/>$edge
  <circle cx="512" cy="512" r="$lagoon" fill="url(#water)"/>
  <path d="$d" fill="none" stroke="url(#land)" stroke-width="$width" stroke-linecap="round"$shadow/>
</svg>
"@
}

$browser = @("$env:ProgramFiles\Google\Chrome\Application\chrome.exe",
    "${env:ProgramFiles(x86)}\Microsoft\Edge\Application\msedge.exe",
    "$env:ProgramFiles\Microsoft\Edge\Application\msedge.exe") | Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $browser) { throw 'Chrome or Edge is needed to render the SVG.' }

New-Item -ItemType Directory -Force $OutDir | Out-Null
$OutDir = (Resolve-Path $OutDir).ProviderPath
$work = Join-Path ([IO.Path]::GetTempPath()) ('atoll-icon-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory $work | Out-Null

function Convert-Svg([string]$svg, [string]$name) {
    $page = Join-Path $work "$name.html"; $png = Join-Path $work "$name.png"
    [IO.File]::WriteAllText($page, "<!DOCTYPE html><style>body{margin:0;overflow:hidden}svg{display:block}</style>$svg")
    $browserArgs = @('--headless=new', '--disable-gpu', '--hide-scrollbars', '--no-first-run', '--force-device-scale-factor=2',
        '--window-size=1024,1024', '--default-background-color=00000000', "--user-data-dir=`"$work\profile`"",
        "--screenshot=`"$png`"", "`"$(([Uri]$page).AbsoluteUri)`"")
    Start-Process $browser $browserArgs -Wait -WindowStyle Hidden
    if (-not (Test-Path $png)) { throw "The browser did not render $name." }
    $image = New-Object System.Drawing.Bitmap $png
    if ($image.Width -ne 2048 -or $image.Height -ne 2048) { throw "Unexpected size: $($image.Width)x$($image.Height)" }
    return $image
}

# Halves the picture while it is far from the target, so that no pixel is skipped.
function Save-Scaled($source, [int]$size, [string]$file) {
    $current = $source
    while ($current.Width -gt $size) {
        $next = [Math]::Max($size, [int]($current.Width / 2))
        $bmp = New-Object System.Drawing.Bitmap $next, $next, ([System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
        $g = [System.Drawing.Graphics]::FromImage($bmp)
        $g.CompositingMode = 'SourceCopy'; $g.InterpolationMode = 'HighQualityBicubic'; $g.PixelOffsetMode = 'HighQuality'
        $wrap = New-Object System.Drawing.Imaging.ImageAttributes
        $wrap.SetWrapMode('TileFlipXY')
        $g.DrawImage($current, (New-Object System.Drawing.Rectangle 0, 0, $next, $next), 0, 0, $current.Width, $current.Height, 'Pixel', $wrap)
        $g.Dispose()
        if ($current -ne $source) { $current.Dispose() }
        $current = $bmp
    }
    $current.Save($file, [System.Drawing.Imaging.ImageFormat]::Png)
    $current.Dispose()
}

try {
    $svg = Get-Svg 224 $false
    [IO.File]::WriteAllText((Join-Path $OutDir 'atoll.svg'), $svg.Replace("`r`n", "`n") + "`n")
    $large = Convert-Svg $svg 'large'
    $small = Convert-Svg (Get-Svg 224 $true) 'small'
    $avatar = Convert-Svg (Get-Svg 0 $false) 'avatar'

    foreach ($size in 16, 24, 32, 48, 64, 128, 256, 512, 1024) {
        $source = if ($size -le 24) { $small } else { $large }
        Save-Scaled $source $size (Join-Path $OutDir "atoll-$size.png")
    }
    Save-Scaled $avatar 1024 (Join-Path $OutDir 'atoll-avatar.png')
    $large.Dispose(); $small.Dispose(); $avatar.Dispose()
} finally {
    Remove-Item -Recurse -Force $work -ErrorAction SilentlyContinue
}

# .ico with PNG-compressed images (supported since Windows Vista).
$pngs = @()
foreach ($size in 16, 24, 32, 48, 64, 128, 256) {
    $pngs += ,@($size, [IO.File]::ReadAllBytes((Join-Path $OutDir "atoll-$size.png")))
}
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
foreach ($p in $pngs) { $w.Write([byte[]]$p[1]) }
$w.Flush()
[IO.File]::WriteAllBytes((Join-Path $OutDir "atoll.ico"), $ms.ToArray())
"ico: $((Get-Item (Join-Path $OutDir 'atoll.ico')).Length) bytes"
