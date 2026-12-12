# Renders the fixed title lettering to PNG (static artwork; the font file itself is never shipped).
# Usage: powershell -ExecutionPolicy Bypass -File render-titles.ps1 <font.otf> <outDir>
param([string]$FontPath, [string]$OutDir)
Add-Type -AssemblyName PresentationCore, PresentationFramework, WindowsBase

$fontDir  = [IO.Path]::GetDirectoryName($FontPath) + '\'
$families = [Windows.Media.Fonts]::GetFontFamilies($fontDir)
$family   = $families | Select-Object -First 1
if (-not $family) { throw "No font family in $fontDir" }
$typeface = New-Object Windows.Media.Typeface($family, [Windows.FontStyles]::Normal, [Windows.FontWeights]::Normal, [Windows.FontStretches]::Normal)
New-Item -ItemType Directory -Force $OutDir | Out-Null

function Render-Text([string]$text, [double]$em, [string]$file, [string]$hex) {
    $ft = New-Object Windows.Media.FormattedText($text, [Globalization.CultureInfo]::InvariantCulture,
        [Windows.FlowDirection]::LeftToRight, $typeface, $em, [Windows.Media.Brushes]::Black, 1.0)
    $geo = $ft.BuildGeometry((New-Object Windows.Point(0, 0)))
    $b = $geo.Bounds
    $pad = [Math]::Ceiling($em * 0.08)
    $w = [int][Math]::Ceiling($b.Width + $pad * 2); $h = [int][Math]::Ceiling($b.Height + $pad * 2)
    $dv = New-Object Windows.Media.DrawingVisual
    $dc = $dv.RenderOpen()
    $shadow = New-Object Windows.Media.TranslateTransform(($pad - $b.X + $em * 0.025), ($pad - $b.Y + $em * 0.035))
    $dc.PushTransform($shadow)
    $dc.DrawGeometry((New-Object Windows.Media.SolidColorBrush([Windows.Media.Color]::FromArgb(150, 0, 0, 0))), $null, $geo)
    $dc.Pop()
    $dc.PushTransform((New-Object Windows.Media.TranslateTransform(($pad - $b.X), ($pad - $b.Y))))
    $brush = New-Object Windows.Media.SolidColorBrush([Windows.Media.ColorConverter]::ConvertFromString($hex))
    $dc.DrawGeometry($brush, $null, $geo)
    $dc.Pop()
    $dc.Close()
    $bmp = New-Object Windows.Media.Imaging.RenderTargetBitmap($w, $h, 96, 96, [Windows.Media.PixelFormats]::Pbgra32)
    $bmp.Render($dv)
    $enc = New-Object Windows.Media.Imaging.PngBitmapEncoder
    $enc.Frames.Add([Windows.Media.Imaging.BitmapFrame]::Create($bmp))
    $fs = [IO.File]::Create((Join-Path $OutDir $file)); $enc.Save($fs); $fs.Close()
    "{0}: {1}x{2}" -f $file, $w, $h
}

$yellow = '#F0C850'
# Rendered at 2x the logical size; the app draws them scaled to the screen DPI.
Render-Text 'gta v saveloader' 152 'title.png'       $yellow
Render-Text 'language'         128 'language.png'    $yellow
Render-Text 'alerta'           128 'alert_es.png'    $yellow
Render-Text 'alert'            128 'alert_en.png'    $yellow
Render-Text 'nuevo perfil'     128 'new_es.png'      $yellow
Render-Text 'new profile'      128 'new_en.png'      $yellow
Render-Text 'renombrar'        128 'rename_es.png'   $yellow
Render-Text 'rename'           128 'rename_en.png'   $yellow
Render-Text 'jugando'          128 'playing_es.png'  $yellow
Render-Text 'playing'          128 'playing_en.png'  $yellow
Render-Text 'importar'         128 'import_es.png'   $yellow
Render-Text 'import'           128 'import_en.png'   $yellow
Render-Text 'sv'               420 'icon.png'        $yellow
