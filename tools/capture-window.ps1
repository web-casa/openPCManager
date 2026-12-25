# Captures the app window as Windows composes it (effects included), unlike the in-app --screenshot.
param([Parameter(Mandatory)][string]$Exe, [Parameter(Mandatory)][string]$Arguments, [Parameter(Mandatory)][string]$Out, [int]$WaitMs = 3500)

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

$process = Start-Process $Exe -ArgumentList $Arguments -PassThru
try {
    Start-Sleep -Milliseconds $WaitMs
    $process.Refresh()
    if ($process.MainWindowHandle -eq [IntPtr]::Zero) { throw 'No window.' }
    $rect = New-Object Win+Rect
    if (-not [Win]::GetWindowRect($process.MainWindowHandle, [ref]$rect)) { throw 'GetWindowRect failed.' }
    $bitmap = New-Object System.Drawing.Bitmap ($rect.Right - $rect.Left), ($rect.Bottom - $rect.Top)
    $graphics = [System.Drawing.Graphics]::FromImage($bitmap)
    $dc = $graphics.GetHdc()
    $printed = [Win]::PrintWindow($process.MainWindowHandle, $dc, 2)
    $graphics.ReleaseHdc($dc)
    if (-not $printed) { throw 'PrintWindow failed.' }
    $bitmap.Save($Out, [System.Drawing.Imaging.ImageFormat]::Png)
    $graphics.Dispose()
    $bitmap.Dispose()
}
finally {
    if (-not $process.HasExited) { $process.Kill() }
}
