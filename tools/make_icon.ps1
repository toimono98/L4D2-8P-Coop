<#
Draws the app icon: a big stencil "8" in bone on the safe room's near-black, over a short bar of emergency red
(the red line under the open tab in the app). One idea at every size: each is drawn on its own pixel grid so
16-32 px stay sharp (the "8" fills more of the tile and the red bar sits on whole pixels).

  tools\make_icon.ps1                 writes L4D2EightPlayer\Assets\app.ico (16-256 px) and app-256.png
  tools\make_icon.ps1 -Preview <png>  also draws every size side by side, on dark and light, to look at
#>
param([string]$Preview)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$assets = Join-Path $root 'L4D2EightPlayer\Assets'
New-Item -ItemType Directory -Force $assets | Out-Null
Add-Type -AssemblyName System.Drawing

$ground = [Drawing.ColorTranslator]::FromHtml('#141110')
$bone = [Drawing.ColorTranslator]::FromHtml('#ebe3d2')
$panel = [Drawing.ColorTranslator]::FromHtml('#26211d')
$red = [Drawing.ColorTranslator]::FromHtml('#a8231b')
$fonts = New-Object Drawing.Text.PrivateFontCollection
$fonts.AddFontFile((Join-Path $root 'L4D2EightPlayer\Fonts\Oswald-Bold.ttf'))
$oswald = $fonts.Families[0]

function RoundRect([float]$x, [float]$y, [float]$w, [float]$h, [float]$r) {
    $p = New-Object Drawing.Drawing2D.GraphicsPath
    $d = 2 * $r
    $p.AddArc($x, $y, $d, $d, 180, 90); $p.AddArc($x + $w - $d, $y, $d, $d, 270, 90)
    $p.AddArc($x + $w - $d, $y + $h - $d, $d, $d, 0, 90); $p.AddArc($x, $y + $h - $d, $d, $d, 90, 90)
    $p.CloseFigure(); $p
}

# design units are a 128 x 128 canvas, scaled to each size
function Draw([int]$size) {
    $bmp = New-Object Drawing.Bitmap $size, $size, ([Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = 'AntiAlias'; $g.PixelOffsetMode = 'HighQuality'; $g.CompositingQuality = 'HighQuality'
    $g.Clear([Drawing.Color]::Transparent)
    $k = $size / 128.0
    $small = $size -le 32

    # the tile: near-black with a slight fall of light from the top, and a faint edge on the larger sizes
    $tile = RoundRect 0 0 128 128 ($(if ($small) { 18 } else { 24 }))
    $g.ScaleTransform($k, $k)
    $fall = New-Object Drawing.Drawing2D.LinearGradientBrush((New-Object Drawing.PointF 0, 0), (New-Object Drawing.PointF 0, 128), $panel, $ground)
    $g.FillPath($fall, $tile)
    if ($size -ge 48) { $g.DrawPath((New-Object Drawing.Pen ([Drawing.Color]::FromArgb(30, $bone)), (1.5 / $k)), (RoundRect 0.75 0.75 126.5 126.5 23)) }

    # the "8": as tall as the tile allows, centred by its ink, a little above the middle to leave room for the bar
    $em = $(if ($small) { 118 } else { 104 })
    $text = New-Object Drawing.Drawing2D.GraphicsPath
    $text.AddString('8', $oswald, [int][Drawing.FontStyle]::Bold, $em, (New-Object Drawing.PointF 0, 0), [Drawing.StringFormat]::GenericTypographic)
    $b = $text.GetBounds()
    $inkH = $(if ($small) { 86 } else { 76 })
    $scale = $inkH / $b.Height
    $m = New-Object Drawing.Drawing2D.Matrix
    $m.Translate(64, $(if ($small) { 54 } else { 56 }))
    $m.Scale($scale, $scale)
    $m.Translate(-($b.X + $b.Width / 2), -($b.Y + $b.Height / 2))
    $text.Transform($m)
    $g.FillPath((New-Object Drawing.SolidBrush $bone), $text)

    # the red bar under it, snapped to whole pixels so it stays crisp when tiny
    $barW = $(if ($small) { 64 } else { 52 }); $barH = $(if ($small) { 14 } else { 9 })
    $barY = $(if ($small) { 104 } else { 104 })
    $px = 1 / $k
    $x0 = [Math]::Round((64 - $barW / 2) * $k) * $px; $y0 = [Math]::Round($barY * $k) * $px
    $w = [Math]::Max(1, [Math]::Round($barW * $k)) * $px; $h = [Math]::Max(1, [Math]::Round($barH * $k)) * $px
    if ($small) { $g.SmoothingMode = 'None' }
    $g.FillPath((New-Object Drawing.SolidBrush $red), (RoundRect $x0 $y0 $w $h ([Math]::Min($h / 2, 3))))
    $g.Dispose()
    $bmp
}

# .ico: 32-bit DIBs for the small sizes (what every Windows tool reads), PNG for 256
$sizes = 16, 20, 24, 32, 40, 48, 64, 96, 128, 256
$images = foreach ($s in $sizes) {
    $bmp = Draw $s
    if ($s -eq 256) {
        $ms = New-Object IO.MemoryStream; $bmp.Save($ms, [Drawing.Imaging.ImageFormat]::Png)
        $bmp.Save((Join-Path $assets 'app-256.png'), [Drawing.Imaging.ImageFormat]::Png)
        , $ms.ToArray()
    }
    else {
        $ms = New-Object IO.MemoryStream; $w = New-Object IO.BinaryWriter $ms
        $w.Write([int]40); $w.Write([int]$s); $w.Write([int]($s * 2)); $w.Write([int16]1); $w.Write([int16]32)
        $w.Write([int]0); $w.Write([int]0); $w.Write([int]0); $w.Write([int]0); $w.Write([int]0); $w.Write([int]0)
        for ($y = $s - 1; $y -ge 0; $y--) { for ($x = 0; $x -lt $s; $x++) { $c = $bmp.GetPixel($x, $y); $w.Write([byte]$c.B); $w.Write([byte]$c.G); $w.Write([byte]$c.R); $w.Write([byte]$c.A) } }
        $stride = [int]([Math]::Ceiling($s / 32.0) * 4)
        for ($y = 0; $y -lt $s; $y++) { $w.Write((New-Object byte[] $stride)) }   # AND mask: alpha does the work
        $w.Flush(); , $ms.ToArray()
    }
    $bmp.Dispose()
}
$ico = New-Object IO.MemoryStream; $w = New-Object IO.BinaryWriter $ico
$w.Write([int16]0); $w.Write([int16]1); $w.Write([int16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $s = $sizes[$i]; $d = $images[$i]
    $w.Write([byte]($(if ($s -ge 256) { 0 } else { $s }))); $w.Write([byte]($(if ($s -ge 256) { 0 } else { $s })))
    $w.Write([byte]0); $w.Write([byte]0); $w.Write([int16]1); $w.Write([int16]32)
    $w.Write([int]$d.Length); $w.Write([int]$offset); $offset += $d.Length
}
foreach ($d in $images) { $w.Write($d) }
$w.Flush()
[IO.File]::WriteAllBytes((Join-Path $assets 'app.ico'), $ico.ToArray())
"wrote $(Join-Path $assets 'app.ico') ($($sizes -join ', ') px, $([Math]::Round($ico.Length / 1KB)) KB)"

# every size at 1:1 on the app's dark and on a light desktop, plus the 256 one, to look the set over
if ($Preview) {
    $shown = 16, 20, 24, 32, 40, 48, 64, 96, 128
    $sheet = New-Object Drawing.Bitmap 760, 560
    $g = [Drawing.Graphics]::FromImage($sheet)
    $g.Clear([Drawing.ColorTranslator]::FromHtml('#0f0d0c'))
    $g.FillRectangle((New-Object Drawing.SolidBrush ([Drawing.ColorTranslator]::FromHtml('#f3f1ee'))), 0, 150, 760, 150)
    foreach ($row in 0, 1) {
        $x = 16
        foreach ($s in $shown) { $i = Draw $s; $g.DrawImage($i, $x, 16 + $row * 150 + (128 - $s) / 2); $x += $s + 14; $i.Dispose() }
    }
    $big = Draw 256; $g.DrawImage($big, 16, 300); $big.Dispose()
    $taskbar = Draw 48; $g.DrawImage($taskbar, 300, 380); $taskbar.Dispose()
    $sheet.Save($Preview, [Drawing.Imaging.ImageFormat]::Png)
    "preview: $Preview"
}
