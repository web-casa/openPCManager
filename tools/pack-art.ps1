# Turns the generated PNGs into the JPEGs the app ships, plus an overview sheet for checking.
param([Parameter(Mandatory)][string]$From, [string]$Sheet)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
$assets = Join-Path $PSScriptRoot '..\src\OpenPCManager.App\Assets'
$jpeg = [Drawing.Imaging.ImageCodecInfo]::GetImageEncoders() | Where-Object MimeType -eq 'image/jpeg'

function Save-Jpeg($name, $folder, [int]$width, [int]$height) {
    $source = [Drawing.Image]::FromFile((Join-Path $From "$name.png"))
    $target = New-Object Drawing.Bitmap $width, $height
    $g = [Drawing.Graphics]::FromImage($target)
    $g.InterpolationMode = 'HighQualityBicubic'
    $g.PixelOffsetMode = 'HighQuality'
    # Fill the frame and keep the bottom: the horizon matters more than the sky.
    $scale = [Math]::Max($width / $source.Width, $height / $source.Height)
    $w = $source.Width * $scale; $h = $source.Height * $scale
    $g.DrawImage($source, [single](($width - $w) / 2), [single]($height - $h), [single]$w, [single]$h)
    $options = New-Object Drawing.Imaging.EncoderParameters 1
    $options.Param[0] = New-Object Drawing.Imaging.EncoderParameter ([Drawing.Imaging.Encoder]::Quality), 90L
    $path = Join-Path (Join-Path $assets $folder) "$name.jpg"
    $target.Save($path, $jpeg, $options)
    $g.Dispose(); $target.Dispose(); $source.Dispose()
    '{0,-16} {1,5:0} KB' -f $name, ((Get-Item $path).Length / 1KB)
}

foreach ($folder in 'Sky', 'Steps') { New-Item -ItemType Directory -Force (Join-Path $assets $folder) | Out-Null }
$skies = foreach ($time in 'day', 'night') { foreach ($weather in 'clear', 'fair', 'overcast') { "$weather-$time" } }
$steps = 'step-check', 'step-clean', 'step-startup', 'step-done'
foreach ($name in $skies) { Save-Jpeg $name 'Sky' 2048 1152 }
foreach ($name in $steps) { Save-Jpeg $name 'Steps' 1080 1080 }

if ($Sheet) {
    $board = New-Object Drawing.Bitmap 1536, 864
    $g = [Drawing.Graphics]::FromImage($board)
    for ($i = 0; $i -lt 6; $i++) {
        $image = [Drawing.Image]::FromFile((Join-Path $assets "Sky\$($skies[$i]).jpg"))
        $g.DrawImage($image, [int](($i % 3) * 512), [int]([Math]::Floor($i / 3) * 432), 508, 286)
        $image.Dispose()
    }
    $board.Save($Sheet)
    $g.Dispose(); $board.Dispose()
}
