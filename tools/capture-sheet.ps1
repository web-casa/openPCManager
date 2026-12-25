# Captures many states of the app, a few windows at a time, and lays them out on contact sheets.
# -Shots: "name|arguments" strings. Every window uses its own settings file in the output folder.
param(
    [Parameter(Mandatory)][string]$Exe,
    [Parameter(Mandatory)][string[]]$Shots,
    [Parameter(Mandatory)][string]$Out,
    [int]$AtOnce = 3,
    [int]$WaitMs = 6000,
    [int]$Columns = 2,
    [int]$CellWidth = 960)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
Add-Type @'
using System;
using System.Runtime.InteropServices;
public static class Win {
    [StructLayout(LayoutKind.Sequential)] public struct Rect { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out Rect r);
    [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr h, IntPtr dc, uint flags);
    [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
}
'@
[void][Win]::SetProcessDPIAware()
New-Item -ItemType Directory -Force $Out | Out-Null

for ($i = 0; $i -lt $Shots.Count; $i += $AtOnce) {
    $batch = $Shots[$i..([Math]::Min($i + $AtOnce, $Shots.Count) - 1)] | ForEach-Object {
        $name, $arguments = $_ -split '\|', 2
        [pscustomobject]@{
            Name    = $name
            Process = Start-Process $Exe -ArgumentList "$arguments --settings `"$Out\$name.json`"" -PassThru
        }
    }
    Start-Sleep -Milliseconds $WaitMs
    foreach ($shot in $batch) {
        try {
            $shot.Process.Refresh()
            if ($shot.Process.HasExited -or $shot.Process.MainWindowHandle -eq [IntPtr]::Zero) { Write-Warning "$($shot.Name): no window"; continue }
            $rect = New-Object Win+Rect
            [void][Win]::GetWindowRect($shot.Process.MainWindowHandle, [ref]$rect)
            $bitmap = New-Object System.Drawing.Bitmap ($rect.Right - $rect.Left), ($rect.Bottom - $rect.Top)
            $graphics = [System.Drawing.Graphics]::FromImage($bitmap)
            $dc = $graphics.GetHdc()
            if (-not [Win]::PrintWindow($shot.Process.MainWindowHandle, $dc, 2)) { Write-Warning "$($shot.Name): PrintWindow failed" }
            $graphics.ReleaseHdc($dc)
            $bitmap.Save("$Out\$($shot.Name).png", [System.Drawing.Imaging.ImageFormat]::Png)
            $graphics.Dispose()
            $bitmap.Dispose()
        }
        finally {
            if (-not $shot.Process.HasExited) { $shot.Process.Kill() }
        }
    }
}

# Sheets of two rows each, so the pictures stay large enough to judge.
$names = @($Shots | ForEach-Object { ($_ -split '\|', 2)[0] } | Where-Object { Test-Path "$Out\$_.png" })
$perSheet = $Columns * 2
for ($s = 0; $s * $perSheet -lt $names.Count; $s++) {
    $images = @($names[($s * $perSheet)..([Math]::Min(($s + 1) * $perSheet, $names.Count) - 1)] | ForEach-Object { [System.Drawing.Image]::FromFile("$Out\$_.png") })
    $heights = @($images | ForEach-Object { [int]($CellWidth * $_.Height / $_.Width) })
    $rows = [Math]::Ceiling($images.Count / $Columns)
    $tops = @(0)
    for ($r = 0; $r -lt $rows; $r++) {
        $tops += $tops[$r] + 12 + ($heights[($r * $Columns)..([Math]::Min(($r + 1) * $Columns, $images.Count) - 1)] | Measure-Object -Maximum).Maximum
    }
    $sheet = New-Object System.Drawing.Bitmap ($Columns * ($CellWidth + 12)), ([int]$tops[$rows])
    $graphics = [System.Drawing.Graphics]::FromImage($sheet)
    $graphics.InterpolationMode = 'HighQualityBicubic'
    $graphics.Clear([System.Drawing.Color]::Gray)
    for ($k = 0; $k -lt $images.Count; $k++) {
        $graphics.DrawImage($images[$k], ($k % $Columns) * ($CellWidth + 12), $tops[[Math]::Floor($k / $Columns)], $CellWidth, $heights[$k])
    }
    $sheet.Save("$Out\sheet-$s.png", [System.Drawing.Imaging.ImageFormat]::Png)
    $graphics.Dispose(); $sheet.Dispose(); $images | ForEach-Object { $_.Dispose() }
    "$Out\sheet-$s.png"
}
