# Builds a multi-size .ico (PNG frames) from the rendered "sv" lettering.
param([string]$Png, [string]$Ico)
Add-Type -AssemblyName System.Drawing
$src = [Drawing.Image]::FromFile($Png)
$sizes = 256, 48, 32, 16
$frames = @()
foreach ($s in $sizes) {
    $bmp = New-Object Drawing.Bitmap($s, $s)
    $g = [Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = 'AntiAlias'; $g.InterpolationMode = 'HighQualityBicubic'; $g.PixelOffsetMode = 'HighQuality'
    $r = [Math]::Max(2, [int]($s * 0.18))
    $path = New-Object Drawing.Drawing2D.GraphicsPath
    $d = $r * 2
    $path.AddArc(0, 0, $d, $d, 180, 90); $path.AddArc($s - $d - 1, 0, $d, $d, 270, 90)
    $path.AddArc($s - $d - 1, $s - $d - 1, $d, $d, 0, 90); $path.AddArc(0, $s - $d - 1, $d, $d, 90, 90); $path.CloseFigure()
    $g.FillPath((New-Object Drawing.SolidBrush([Drawing.Color]::FromArgb(255, 20, 22, 26))), $path)
    $w = $s * 0.86; $h = $w * $src.Height / $src.Width
    $g.DrawImage($src, [single](($s - $w) / 2), [single](($s - $h) / 2), [single]$w, [single]$h)
    $g.Dispose()
    $ms = New-Object IO.MemoryStream
    $bmp.Save($ms, [Drawing.Imaging.ImageFormat]::Png)
    $frames += , @($s, $ms.ToArray())
    $bmp.Dispose()
}
$out = New-Object IO.BinaryWriter([IO.File]::Create($Ico))
$out.Write([uint16]0); $out.Write([uint16]1); $out.Write([uint16]$frames.Count)
$offset = 6 + 16 * $frames.Count
foreach ($f in $frames) {
    $s = $f[0]; $bytes = $f[1]
    $dim = if ($s -ge 256) { 0 } else { $s }
    $out.Write([byte]$dim); $out.Write([byte]$dim); $out.Write([byte]0); $out.Write([byte]0)
    $out.Write([uint16]1); $out.Write([uint16]32); $out.Write([uint32]$bytes.Length); $out.Write([uint32]$offset)
    $offset += $bytes.Length
}
foreach ($f in $frames) { $out.Write([byte[]]$f[1]) }
$out.Close(); $src.Dispose()
"icon: $Ico"
