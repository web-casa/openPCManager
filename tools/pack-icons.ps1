# Cuts the generated icon sheet (4 x 3 cells, transparent) into the PNGs the app ships.
# Every icon is trimmed and centred, then scaled to the same visual weight.
param([Parameter(Mandatory)][string]$From, [string]$Out = "$PSScriptRoot\..\src\OpenPCManager.App\Assets\Icons", [int]$Size = 160)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
Add-Type -ReferencedAssemblies System.Drawing -TypeDefinition @"
using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
public static class Trim {
    // Removes the faint dust a generator leaves in transparent areas and returns the drawn area.
    public static Rectangle Clean(Bitmap image, Rectangle cell) {
        var data = image.LockBits(cell, ImageLockMode.ReadWrite, PixelFormat.Format32bppArgb);
        var bytes = new byte[cell.Width * 4];
        int left = cell.Width, top = cell.Height, right = 0, bottom = 0;
        for (int y = 0; y < cell.Height; y++) {
            var row = IntPtr.Add(data.Scan0, y * data.Stride);
            Marshal.Copy(row, bytes, 0, bytes.Length);
            for (int x = 0; x < cell.Width; x++) {
                int at = x * 4;
                if (bytes[at + 3] < 40) { bytes[at + 3] = 0; continue; }
                if (bytes[at + 3] < 160) continue;
                left = Math.Min(left, x); right = Math.Max(right, x);
                top = Math.Min(top, y); bottom = Math.Max(bottom, y);
            }
            Marshal.Copy(bytes, 0, row, bytes.Length);
        }
        image.UnlockBits(data);
        return Rectangle.FromLTRB(cell.X + left, cell.Y + top, cell.X + right + 1, cell.Y + bottom + 1);
    }
}
"@

function Save-Icon($sheet, $cell, [string]$name) {
    $area = [Trim]::Clean($sheet, $cell)
    # Square icons look larger than tall ones, so aim between equal area and equal height.
    $longest = [Math]::Max($area.Width, $area.Height)
    $mean = [Math]::Sqrt($area.Width * $area.Height)
    $scale = [Math]::Min($Size * 0.98 / $longest, $Size * 0.86 / $mean)
    $target = New-Object Drawing.Bitmap $Size, $Size, ([Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [Drawing.Graphics]::FromImage($target)
    $g.InterpolationMode = 'HighQualityBicubic'
    $g.PixelOffsetMode = 'HighQuality'
    $g.CompositingQuality = 'HighQuality'
    $w = $area.Width * $scale; $h = $area.Height * $scale
    $g.DrawImage($sheet, (New-Object Drawing.RectangleF (($Size - $w) / 2), (($Size - $h) / 2), $w, $h), (New-Object Drawing.RectangleF $area.X, $area.Y, $area.Width, $area.Height), 'Pixel')
    $target.Save((Join-Path $Out "$name.png"), [Drawing.Imaging.ImageFormat]::Png)
    $g.Dispose(); $target.Dispose()
}

New-Item -ItemType Directory -Force $Out | Out-Null
$names = 'check', $null, 'clean', 'boost', 'startup', 'uninstall', 'leftovers', 'history', 'settings', 'files', 'web', $null
$sheet = New-Object Drawing.Bitmap (Join-Path $From 'icons.png')
$cellWidth = $sheet.Width / 4; $cellHeight = $sheet.Height / 3
for ($i = 0; $i -lt $names.Count; $i++) {
    if ($names[$i]) { Save-Icon $sheet (New-Object Drawing.Rectangle ([int](($i % 4) * $cellWidth)), ([int]([Math]::Floor($i / 4) * $cellHeight)), ([int]$cellWidth), ([int]$cellHeight)) $names[$i] }
}
$sheet.Dispose()
$shield = New-Object Drawing.Bitmap (Join-Path $From 'icon-shield.png')
Save-Icon $shield (New-Object Drawing.Rectangle 0, 0, $shield.Width, $shield.Height) 'security'
$shield.Dispose()
Get-ChildItem $Out -Filter *.png | ForEach-Object { '{0,-14} {1,4:0} KB' -f $_.BaseName, ($_.Length / 1KB) }