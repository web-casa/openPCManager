# Renders the app screens the site uses: every theme style, both layouts, light and dark, zh and en.
#   powershell -ExecutionPolicy Bypass -File website-fluent\tools\shots.ps1 -Exe <openPCManager.exe> -Out <dir>
# Off screen, from made-up cache files; nothing from this PC appears in the pictures.
# Drawn at twice the size for sharp pictures. The released app renders screenshots at 1x only, so build it
# from a throwaway worktree with screenshot-scale.patch applied (git apply), which adds --scale.
param([Parameter(Mandatory)][string]$Exe, [Parameter(Mandatory)][string]$Out)
$ErrorActionPreference = 'Stop'
$root = Join-Path $env:LOCALAPPDATA 'Temp\opcm-fluent-shots-root'
if (Test-Path $root) { Remove-Item -LiteralPath $root -Recurse -Force }
New-Item -ItemType Directory -Force $root, $Out | Out-Null
[IO.File]::WriteAllBytes((Join-Path $root '.openpcmanager-test-root'), [Text.Encoding]::UTF8.GetBytes('openpcmanager-test-root-v1'))
$old = (Get-Date).AddDays(-30)
foreach ($entry in @(@('local\Temp', 14, 38MB), @('local\Google\Chrome\User Data\Default\Cache\Cache_Data', 36, 27MB))) {
  $path = Join-Path $root $entry[0]
  New-Item -ItemType Directory -Force $path | Out-Null
  for ($i = 0; $i -lt $entry[1]; $i++) {
    $file = Join-Path $path ("f_{0:x6}.tmp" -f ($i * 977 + 13))
    $stream = [IO.File]::Create($file); $stream.SetLength([long]$entry[2]); $stream.Close()
    (Get-Item -LiteralPath $file).LastWriteTime = $old
  }
}
$settings = Join-Path $root 'settings.json'
foreach ($lang in 'zh-Hans', 'en') {
  foreach ($style in 'sky-blue', 'clay', 'flat', 'ink', 'pixel', 'neon', 'aurora', 'botanical', 'riso') {
    foreach ($theme in 'Light', 'Dark') {
      foreach ($shell in 'Simple', 'Classic') {
        $png = Join-Path $Out ("{0}-{1}-{2}-{3}.png" -f $lang, $style, $shell.ToLower(), $theme.ToLower())
        if (Test-Path $png) { continue }
        $all = @('--lang', $lang, '--theme', $theme, '--style', $style, '--shell', $shell, '--page', 'Home', '--size', '1280x820', '--scale', '2',
                 '--scan-root', "`"$root`"", '--settings', "`"$settings`"", '--screenshot', "`"$png`"")
        $process = Start-Process -FilePath $Exe -ArgumentList $all -PassThru -WindowStyle Hidden
        if (-not $process.WaitForExit(45000)) { Stop-Process -Id $process.Id -Force; Write-Warning "$lang $style $shell $theme timed out" }
        elseif (-not (Test-Path $png)) { Write-Warning "$lang $style $shell $theme produced nothing (exit $($process.ExitCode))" }
      }
    }
  }
}
Remove-Item -LiteralPath $root -Recurse -Force
Write-Output "screens written to $Out"
