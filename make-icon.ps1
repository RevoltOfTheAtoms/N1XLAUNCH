# Draws the N1XLaunch Dev icon: src\app.ico and the Copilot key helper's logos. Run it after changing the design.
# Shapes sit on a 16-unit grid and snap to whole pixels, so the small sizes stay sharp.
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName PresentationCore, WindowsBase

function Get-IconPng([int]$size) {
    $u = $size / 16
    $snap = { param($v) [Math]::Round($v * $u, [MidpointRounding]::AwayFromZero) }
    $brush = { param($c) New-Object Windows.Media.SolidColorBrush ([Windows.Media.ColorConverter]::ConvertFromString($c)) }
    $stem = & $snap 2.25
    $left = & $snap 3.5; $right = $size - $left - $stem
    $top = & $snap 3.5; $bottom = $size - $top

    $v = New-Object Windows.Media.DrawingVisual
    $d = $v.RenderOpen()
    $d.DrawRoundedRectangle((& $brush '#F1F3F4'), $null, (New-Object Windows.Rect 0, 0, $size, $size), 3.5 * $u, 3.5 * $u)
    # The original's colours with light and dark swapped. The green is darker, to stand out on the light background.
    $w = 3.1 * $u
    $g = New-Object Windows.Media.StreamGeometry
    $c = $g.Open()
    $c.BeginFigure((New-Object Windows.Point $left, $top), $true, $true)
    foreach ($p in @(($left + $w), $top), @(($right + $stem), $bottom), @(($right + $stem - $w), $bottom)) {
        $c.LineTo((New-Object Windows.Point $p[0], $p[1]), $true, $false)
    }
    $c.Close()
    $d.DrawGeometry((& $brush '#2FA55A'), $null, $g)
    foreach ($x in $left, $right) {
        $d.DrawRectangle((& $brush '#1A1D20'), $null, (New-Object Windows.Rect $x, $top, $stem, ($bottom - $top)))
    }
    $d.Close()

    $b = New-Object Windows.Media.Imaging.RenderTargetBitmap $size, $size, 96, 96, ([Windows.Media.PixelFormats]::Pbgra32)
    $b.Render($v)
    $e = New-Object Windows.Media.Imaging.PngBitmapEncoder
    $e.Frames.Add([Windows.Media.Imaging.BitmapFrame]::Create($b))
    $m = New-Object IO.MemoryStream
    $e.Save($m)
    , $m.ToArray()
}

$sizes = 16, 20, 24, 32, 40, 48, 64, 128, 256
$images = @{}
foreach ($s in $sizes) { $images[$s] = Get-IconPng $s }
$out = New-Object IO.BinaryWriter ([IO.File]::Create("$PSScriptRoot\src\app.ico"))
try {
    $out.Write([uint16]0); $out.Write([uint16]1); $out.Write([uint16]$sizes.Count)
    $offset = 6 + 16 * $sizes.Count
    foreach ($s in $sizes) {
        $out.Write([byte]($s % 256)); $out.Write([byte]($s % 256)); $out.Write([uint16]0)
        $out.Write([uint16]1); $out.Write([uint16]32)
        $out.Write([uint32]$images[$s].Length); $out.Write([uint32]$offset)
        $offset += $images[$s].Length
    }
    foreach ($s in $sizes) { $out.Write([byte[]]$images[$s]) }
}
finally { $out.Close() }
foreach ($s in 44, 150) { [IO.File]::WriteAllBytes("$PSScriptRoot\key\Assets\Logo$s.png", (Get-IconPng $s)) }
