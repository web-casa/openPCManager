# Draws the app icon (a sun on its path over the horizon) at every size Windows asks for.
# Small sizes drop detail instead of shrinking it, and a light rim keeps the icon visible on blue.
param([string]$Out = "$PSScriptRoot\..\src\OpenPCManager.App\Assets\AppIcon.ico", [string]$Preview)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName PresentationCore, PresentationFramework, WindowsBase

function New-Color([string]$hex) { [Windows.Media.ColorConverter]::ConvertFromString($hex) }
function New-Fill([string]$hex) { New-Object Windows.Media.SolidColorBrush (New-Color $hex) }

function Get-IconPng([int]$size) {
    $small = $size -le 24
    $visual = New-Object Windows.Media.DrawingVisual
    $dc = $visual.RenderOpen()
    $dc.PushTransform((New-Object Windows.Media.ScaleTransform ($size / 256), ($size / 256)))

    $plate = New-Object Windows.Media.RectangleGeometry (New-Object Windows.Rect 4, 4, 248, 248), 58, 58
    $dc.PushClip($plate)
    $sky = New-Object Windows.Media.LinearGradientBrush (New-Color '#1257C4'), (New-Color '#5AA5F5'), 90
    $dc.DrawRectangle($sky, $null, (New-Object Windows.Rect 0, 0, 256, 256))

    if ($small) {
        $dc.DrawEllipse((New-Fill '#FFD9A3'), (New-Object Windows.Media.Pen ([Windows.Media.Brushes]::White), 14), (New-Object Windows.Point 128, 108), 52, 52)
    }
    else {
        $path = [Windows.Media.Geometry]::Parse('M 44,196 A 84,104 0 0 1 212,196')
        $dc.DrawGeometry($null, (New-Object Windows.Media.Pen (New-Fill '#D9FFFFFF'), 13), $path)
        $dc.DrawEllipse((New-Fill '#FFD9A3'), (New-Object Windows.Media.Pen ([Windows.Media.Brushes]::White), 10), (New-Object Windows.Point 98, 98), 33, 33)
    }

    # The far shore and the lake.
    $dc.DrawGeometry((New-Fill '#143E80'), $null, [Windows.Media.Geometry]::Parse('M 0,184 C 60,160 96,170 132,180 C 176,192 214,164 256,176 L 256,256 L 0,256 Z'))
    $dc.Pop()
    $rim = 5
    if ($small) { $rim = 12 }
    $dc.DrawGeometry($null, (New-Object Windows.Media.Pen (New-Fill '#A6FFFFFF'), $rim), $plate)
    $dc.Close()

    $bitmap = New-Object Windows.Media.Imaging.RenderTargetBitmap $size, $size, 96, 96, ([Windows.Media.PixelFormats]::Pbgra32)
    $bitmap.Render($visual)
    $encoder = New-Object Windows.Media.Imaging.PngBitmapEncoder
    $encoder.Frames.Add([Windows.Media.Imaging.BitmapFrame]::Create($bitmap))
    $stream = New-Object IO.MemoryStream
    $encoder.Save($stream)
    , $stream.ToArray()
}

$sizes = 16, 20, 24, 32, 40, 48, 64, 256
$pictures = $sizes | ForEach-Object { , (Get-IconPng $_) }

$file = New-Object IO.MemoryStream
$writer = New-Object IO.BinaryWriter $file
$writer.Write([uint16]0); $writer.Write([uint16]1); $writer.Write([uint16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $side = [byte]($sizes[$i] % 256)
    $writer.Write($side); $writer.Write($side); $writer.Write([uint16]0)
    $writer.Write([uint16]1); $writer.Write([uint16]32)
    $writer.Write([uint32]$pictures[$i].Length); $writer.Write([uint32]$offset)
    $offset += $pictures[$i].Length
}
foreach ($picture in $pictures) { $writer.Write([byte[]]$picture) }
[IO.File]::WriteAllBytes([IO.Path]::GetFullPath($Out), $file.ToArray())

if ($Preview) { [IO.File]::WriteAllBytes($Preview, $pictures[-1]) }
