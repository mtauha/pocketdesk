<#
Generates every Connector icon from one design: a blue ring on a near-black rounded square.
  - web/public/icon-180.png, icon-192.png, icon-512.png   (phone Home Screen / PWA)
  - agent/src/Connector.Agent/connector.ico               (tray, windows, Connector.exe; 16-256 px)
Small sizes get a proportionally thicker ring so the tray icon stays crisp.
Run from the repo root:  powershell -ExecutionPolicy Bypass -File tools\make-icons.ps1
#>
Add-Type -AssemblyName System.Drawing
$root = Split-Path -Parent $PSScriptRoot
$background = [System.Drawing.Color]::FromArgb(15, 17, 21)
$ring = [System.Drawing.Color]::FromArgb(10, 124, 255)

function New-IconBitmap([int]$size, [bool]$rounded) {
  $bmp = New-Object System.Drawing.Bitmap $size, $size, ([System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
  $g = [System.Drawing.Graphics]::FromImage($bmp)
  $g.SmoothingMode = 'AntiAlias'
  $g.PixelOffsetMode = 'HighQuality'
  $g.Clear([System.Drawing.Color]::Transparent)
  $bg = New-Object System.Drawing.SolidBrush $background
  if ($rounded) {
    # Desktop icons get their own rounded square; iOS applies its own mask, so PWA icons stay full-bleed.
    $r = [Math]::Max(2, $size * 0.22)
    $path = New-Object System.Drawing.Drawing2D.GraphicsPath
    $d = $r * 2
    $path.AddArc(0, 0, $d, $d, 180, 90); $path.AddArc($size - $d - 1, 0, $d, $d, 270, 90)
    $path.AddArc($size - $d - 1, $size - $d - 1, $d, $d, 0, 90); $path.AddArc(0, $size - $d - 1, $d, $d, 90, 90)
    $path.CloseFigure()
    $g.FillPath($bg, $path)
  } else {
    $g.FillRectangle($bg, 0, 0, $size, $size)
  }
  $stroke = if ($size -le 24) { $size * 0.14 } elseif ($size -le 48) { $size * 0.11 } else { $size * 0.08 }
  $margin = if ($size -le 24) { $size * 0.24 } else { $size * 0.28 }
  $pen = New-Object System.Drawing.Pen $ring, $stroke
  $g.DrawEllipse($pen, $margin, $margin, $size - 2 * $margin, $size - 2 * $margin)
  $g.Dispose()
  return $bmp
}

function Get-PngBytes([System.Drawing.Bitmap]$bmp) {
  $ms = New-Object System.IO.MemoryStream
  $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
  return ,$ms.ToArray()
}

# PWA / Home Screen icons (full-bleed; identical design to the original S4 icon)
foreach ($size in 180, 192, 512) {
  $bmp = New-IconBitmap $size $false
  $bmp.Save((Join-Path $root "web\public\icon-$size.png"), [System.Drawing.Imaging.ImageFormat]::Png)
  $bmp.Dispose()
}

# Classic 32-bit DIB frame (BITMAPINFOHEADER + bottom-up BGRA + empty AND mask) — readable by every icon loader.
function Get-DibBytes([System.Drawing.Bitmap]$bmp) {
  $s = $bmp.Width
  $ms = New-Object System.IO.MemoryStream
  $bw = New-Object System.IO.BinaryWriter $ms
  $bw.Write([uint32]40); $bw.Write([int32]$s); $bw.Write([int32]($s * 2)); $bw.Write([uint16]1); $bw.Write([uint16]32)
  $bw.Write([uint32]0); $bw.Write([uint32]0); $bw.Write([int32]0); $bw.Write([int32]0); $bw.Write([uint32]0); $bw.Write([uint32]0)
  for ($y = $s - 1; $y -ge 0; $y--) {
    for ($x = 0; $x -lt $s; $x++) { $c = $bmp.GetPixel($x, $y); $bw.Write([byte]$c.B); $bw.Write([byte]$c.G); $bw.Write([byte]$c.R); $bw.Write([byte]$c.A) }
  }
  $maskRow = [int]([Math]::Ceiling($s / 32.0) * 4)
  $bw.Write((New-Object byte[] ($maskRow * $s)))
  $bw.Flush()
  return ,$ms.ToArray()
}

# Windows .ico: DIB frames up to 64 px, PNG for 256 px (the standard layout)
$sizes = 16, 20, 24, 32, 40, 48, 64, 256
$frames = foreach ($s in $sizes) { $b = New-IconBitmap $s $true; if ($s -ge 256) { , (Get-PngBytes $b) } else { , (Get-DibBytes $b) }; $b.Dispose() }
$out = New-Object System.IO.MemoryStream
$w = New-Object System.IO.BinaryWriter $out
$w.Write([uint16]0); $w.Write([uint16]1); $w.Write([uint16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
  $s = $sizes[$i]; $len = $frames[$i].Length
  $w.Write([byte]($(if ($s -ge 256) { 0 } else { $s }))); $w.Write([byte]($(if ($s -ge 256) { 0 } else { $s })))
  $w.Write([byte]0); $w.Write([byte]0); $w.Write([uint16]1); $w.Write([uint16]32)
  $w.Write([uint32]$len); $w.Write([uint32]$offset)
  $offset += $len
}
foreach ($f in $frames) { $w.Write($f) }
$w.Flush()
[IO.File]::WriteAllBytes((Join-Path $root "agent\src\Connector.Agent\connector.ico"), $out.ToArray())
"icons written: web/public/icon-{180,192,512}.png, agent/src/Connector.Agent/connector.ico ($($sizes -join ', ') px)"
