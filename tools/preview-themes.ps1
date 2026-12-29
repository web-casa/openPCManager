# Opens the app on made-up cache files so the theme styles can be tried by hand.
#   powershell -ExecutionPolicy Bypass -File tools\preview-themes.ps1 [-Shell Classic|Simple] [-Style clay] [-Theme Light|Dark]
# Cleaning is confined to a temporary test root, and your own settings file is not read or written.
# Switch styles inside the app: Settings -> Theme style.
param([ValidateSet('Classic', 'Simple')][string]$Shell = 'Classic',
      [string]$Style = 'clay',
      [ValidateSet('Light', 'Dark', 'System')][string]$Theme = 'Light')
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
$exe = Join-Path $repo 'src\OpenPCManager.App\bin\Release\net11.0-windows\openPCManager.exe'
if (-not (Test-Path $exe)) { throw "Build first: dotnet build openPCManager.slnx -c Release" }

$root = Join-Path $env:LOCALAPPDATA 'Temp\opcm-theme-preview'
New-Item -ItemType Directory -Force (Join-Path $root 'local\Temp') | Out-Null
[IO.File]::WriteAllBytes((Join-Path $root '.openpcmanager-test-root'), [Text.Encoding]::UTF8.GetBytes('openpcmanager-test-root-v1'))
$old = (Get-Date).AddDays(-30)
$sets = @{
  'local\Temp' = 14, 38MB
  'local\Microsoft\Edge\User Data\Default\Cache\Cache_Data' = 40, 21MB
  'local\Google\Chrome\User Data\Default\Cache\Cache_Data' = 36, 27MB
  'local\Microsoft\Windows\Explorer' = 6, 16MB
  'local\D3DSCache' = 8, 14MB
}
foreach ($dir in $sets.Keys) {
  $path = Join-Path $root $dir
  New-Item -ItemType Directory -Force $path | Out-Null
  $count, $size = $sets[$dir]
  for ($i = 0; $i -lt $count; $i++) {
    $file = Join-Path $path $(if ($dir -like '*Explorer') { "thumbcache_$i.db" } else { "f_{0:x6}.tmp" -f ($i * 977 + 13) })
    if (Test-Path $file) { continue }
    $stream = [IO.File]::Create($file); $stream.SetLength([long]$size); $stream.Close()
    (Get-Item -LiteralPath $file).LastWriteTime = $old
  }
}
$app = Start-Process -FilePath $exe -PassThru -ArgumentList @('--shell', $Shell, '--theme', $Theme, '--style', $Style, '--lang', 'zh-Hans',
  '--scan-root', "`"$root`"", '--settings', "`"$(Join-Path $root 'settings.json')`"")
Write-Output "Started (PID $($app.Id)). Settings -> theme style switches between the nine."
