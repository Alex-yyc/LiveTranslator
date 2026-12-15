# Generate multi-resolution artwork matching the waveform drawn in MainWindow.
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
$ico = [IO.BinaryWriter]::new([IO.File]::Create("$PSScriptRoot/../src/Desktop/LiveTranslator.ico"))
$sizes = @(16,24,32,48,64,128,256)
$images = @()
try {
    $ico.Write([int16]0)
    $ico.Write([int16]1)
    $ico.Write([int16]$sizes.Length)
    $offset=6+16*$sizes.Length
    foreach ($size in $sizes) {
        $bmp = [Drawing.Bitmap]::new($size,$size)
        $g = [Drawing.Graphics]::FromImage($bmp)
        $g.SmoothingMode = [Drawing.Drawing2D.SmoothingMode]::AntiAlias
        $g.ScaleTransform($size/34.0,$size/34.0)
        $bg=[Drawing.Drawing2D.GraphicsPath]::new()
        $bg.AddArc(0,0,18,18,180,90)
        $bg.AddArc(16,0,18,18,270,90)
        $bg.AddArc(16,16,18,18,0,90)
        $bg.AddArc(0,16,18,18,90,90)
        $bg.CloseFigure()
        $brush=[Drawing.SolidBrush]::new([Drawing.Color]::FromArgb(0,121,110))
        $g.FillPath($brush,$bg)
        $pen=[Drawing.Pen]::new([Drawing.Color]::White,2.7)
        $pen.StartCap=$pen.EndCap=[Drawing.Drawing2D.LineCap]::Round
        $x=7
        foreach ($h in @(2,6,10,4,2)) {
            $g.DrawLine($pen,$x,(17-$h),$x,(17+$h))
            $x += 5
        }
        $ms=[IO.MemoryStream]::new()
        $bmp.Save($ms,[Drawing.Imaging.ImageFormat]::Png)
        $images += ,$ms.ToArray()
        $ico.Write([byte]($size%256))
        $ico.Write([byte]($size%256))
        $ico.Write([int16]0)
        $ico.Write([int16]1)
        $ico.Write([int16]32)
        $ico.Write([int]$ms.Length)
        $ico.Write([int]$offset)
        $offset += $ms.Length
        $ms.Dispose()
        $pen.Dispose()
        $brush.Dispose()
        $bg.Dispose()
        $g.Dispose()
        $bmp.Dispose()
    }
    foreach ($bytes in $images) { $ico.Write([byte[]]$bytes) }
} finally { $ico.Dispose() }
