# Renders the HistScope icon at each size and packs them into histscope.ico (PNG-compressed entries).
# Usage: pwsh -File make-icon.ps1   (writes histscope.ico and histscope-256.png next to this script)
Add-Type -AssemblyName System.Drawing
$ErrorActionPreference = 'Stop'
$here = Split-Path -Parent $MyInvocation.MyCommand.Path

function RoundRect([float]$x, [float]$y, [float]$w, [float]$h, [float]$r) {
    $p = New-Object System.Drawing.Drawing2D.GraphicsPath
    $d = 2 * $r
    $p.AddArc($x, $y, $d, $d, 180, 90); $p.AddArc($x + $w - $d, $y, $d, $d, 270, 90)
    $p.AddArc($x + $w - $d, $y + $h - $d, $d, $d, 0, 90); $p.AddArc($x, $y + $h - $d, $d, $d, 90, 90)
    $p.CloseFigure(); return $p
}
function C([string]$hex, [int]$a = 255) { $c = [System.Drawing.ColorTranslator]::FromHtml($hex); [System.Drawing.Color]::FromArgb($a, $c) }

function Render([int]$s) {
    $bmp = New-Object System.Drawing.Bitmap $s, $s, ([System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = 'AntiAlias'; $g.PixelOffsetMode = 'HighQuality'; $g.Clear([System.Drawing.Color]::Transparent)
    $f = [float]$s

    # Tile: deep-blue gradient rounded square
    $m = [Math]::Max(0.5, $f * 0.03)
    $tile = RoundRect $m $m ($f - 2 * $m) ($f - 2 * $m) ($f * 0.22)
    $grad = New-Object System.Drawing.Drawing2D.LinearGradientBrush (New-Object System.Drawing.PointF 0, 0), (New-Object System.Drawing.PointF $f, $f), (C '#3B82F6'), (C '#1E3A8A')
    $g.FillPath($grad, $tile)
    if ($s -ge 32) {   # soft top highlight
        $hl = New-Object System.Drawing.Drawing2D.LinearGradientBrush (New-Object System.Drawing.PointF 0, 0), (New-Object System.Drawing.PointF 0, ($f * 0.5)), (C '#FFFFFF' 45), (C '#FFFFFF' 0)
        $g.SetClip((New-Object System.Drawing.RectangleF 0, 0, $f, ($f * 0.5)))   # brush tiles past its end; clip it
        $g.FillPath($hl, $tile); $g.ResetClip()
    }

    # Browser window
    $wx = $f * 0.16; $wy = $f * 0.20; $ww = $f * 0.58; $wh = $f * 0.50
    $win = RoundRect $wx $wy $ww $wh ($f * 0.07)
    $g.FillPath((New-Object System.Drawing.SolidBrush (C '#F8FAFC')), $win)
    $barH = $f * 0.12
    $g.SetClip($win); $g.FillRectangle((New-Object System.Drawing.SolidBrush (C '#CBD5E1')), $wx, $wy, $ww, $barH); $g.ResetClip()
    if ($s -ge 48) {
        $dr = $f * 0.022
        foreach ($i in 0..2) { $g.FillEllipse((New-Object System.Drawing.SolidBrush (C @('#EF4444', '#F59E0B', '#22C55E')[$i])), $wx + $f * 0.05 + $i * $f * 0.06 - $dr, $wy + $barH / 2 - $dr, 2 * $dr, 2 * $dr) }
    }
    if ($s -ge 24) {   # history list lines
        $lp = New-Object System.Drawing.Pen (C '#94A3B8'), ([Math]::Max(1, $f * 0.035)); $lp.StartCap = 'Round'; $lp.EndCap = 'Round'
        foreach ($i in 0..2) {
            $ly = $wy + $barH + $f * (0.09 + $i * 0.085)
            $g.DrawLine($lp, $wx + $f * 0.06, $ly, $wx + $f * (0.30 - $i * 0.05), $ly)
        }
    }

    # Magnifier with a clock in the lens
    $cx = $f * 0.63; $cy = $f * 0.61; $r = $f * 0.19
    $hp = New-Object System.Drawing.Pen (C '#0F172A'), ($f * 0.10); $hp.StartCap = 'Round'; $hp.EndCap = 'Round'
    $g.DrawLine($hp, $cx + $r * 0.72, $cy + $r * 0.72, $f * 0.86, $f * 0.84)
    $hp2 = New-Object System.Drawing.Pen (C '#F59E0B'), ($f * 0.065); $hp2.StartCap = 'Round'; $hp2.EndCap = 'Round'
    $g.DrawLine($hp2, $cx + $r * 0.95, $cy + $r * 0.95, $f * 0.855, $f * 0.835)
    $g.FillEllipse((New-Object System.Drawing.SolidBrush (C '#DBEAFE')), $cx - $r, $cy - $r, 2 * $r, 2 * $r)
    $rp = New-Object System.Drawing.Pen (C '#0F172A'), ([Math]::Max(1.2, $f * 0.055))
    $g.DrawEllipse($rp, $cx - $r, $cy - $r, 2 * $r, 2 * $r)
    if ($s -ge 32) {
        $kp = New-Object System.Drawing.Pen (C '#1D4ED8'), ([Math]::Max(1, $f * 0.035)); $kp.StartCap = 'Round'; $kp.EndCap = 'Round'
        $g.DrawLine($kp, $cx, $cy, $cx, $cy - $r * 0.58)                 # minute hand (12)
        $g.DrawLine($kp, $cx, $cy, $cx - $r * 0.45, $cy + $r * 0.10)     # hour hand (~9) - rewinding time
        $g.FillEllipse((New-Object System.Drawing.SolidBrush (C '#1D4ED8')), $cx - $f * 0.022, $cy - $f * 0.022, $f * 0.044, $f * 0.044)
    }
    $g.Dispose()
    return $bmp
}

$sizes = 16, 20, 24, 32, 40, 48, 64, 96, 128, 256
$pngs = foreach ($s in $sizes) {
    $b = Render $s; $ms = New-Object System.IO.MemoryStream
    $b.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
    if ($s -eq 256) { $b.Save((Join-Path $here 'histscope-256.png'), [System.Drawing.Imaging.ImageFormat]::Png) }
    $b.Dispose(); , $ms.ToArray()
}

$out = New-Object System.IO.MemoryStream; $w = New-Object System.IO.BinaryWriter $out
$w.Write([UInt16]0); $w.Write([UInt16]1); $w.Write([UInt16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $d = if ($sizes[$i] -ge 256) { 0 } else { $sizes[$i] }
    $w.Write([byte]$d); $w.Write([byte]$d); $w.Write([byte]0); $w.Write([byte]0)
    $w.Write([UInt16]1); $w.Write([UInt16]32); $w.Write([UInt32]$pngs[$i].Length); $w.Write([UInt32]$offset)
    $offset += $pngs[$i].Length
}
foreach ($p in $pngs) { $w.Write($p) }
[System.IO.File]::WriteAllBytes((Join-Path $here 'histscope.ico'), $out.ToArray())
"Wrote histscope.ico ($($sizes -join ', ') px)"
