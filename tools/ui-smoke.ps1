# Clicks and types through first launch, the main flows and the settings with
# Windows UI Automation. Uses a throwaway settings file and scans throwaway folders,
# so real settings and user files are untouched.
# Ends with PASS (exit 0), PARTIAL (exit 2: something could not be checked) or an error.
# -Stress also switches interface 50 times and reports memory, handles and windows.
param([Parameter(Mandatory)][string]$Exe, [switch]$Stress)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes, System.Windows.Forms
Add-Type @'
using System;
using System.Runtime.InteropServices;
public static class Foreground {
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
}
'@

$trustedTemp = Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'Temp'
$work = Join-Path $trustedTemp ('openpcmanager-smoke-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory $work | Out-Null
$settings = Join-Path $work 'settings.json'
$skipped = @()

# Files for the scanner to find, a few days old.
$scanRoot = Join-Path $work 'scan'
New-Item -ItemType Directory -Force $scanRoot | Out-Null
[IO.File]::WriteAllBytes((Join-Path $scanRoot '.openpcmanager-test-root'), [Text.Encoding]::ASCII.GetBytes('openpcmanager-test-root-v1'))
foreach ($file in 'local\Temp\setup.tmp', 'local\Microsoft\Edge\User Data\Default\Cache\data_0',
    'local\Google\Chrome\User Data\Default\Cache\data_0', 'local\Microsoft\Windows\Explorer\thumbcache_32.db',
    'local\CrashDumps\app.dmp', 'local\npm-cache\_cacache\content.tgz') {
    $path = Join-Path $scanRoot $file
    New-Item -ItemType Directory -Force (Split-Path $path) | Out-Null
    [IO.File]::WriteAllBytes($path, (New-Object byte[] 2MB))
    [IO.File]::SetLastWriteTimeUtc($path, [DateTime]::UtcNow.AddDays(-3))
}
function Get-Fixtures {
    Get-ChildItem (Join-Path $scanRoot 'local') -Recurse -File | Sort-Object FullName |
        ForEach-Object { "$($_.FullName)|$($_.Length)|$($_.LastWriteTimeUtc.Ticks)" }
}

$app = Start-Process $Exe -PassThru -ArgumentList "--settings `"$settings`" --lang en --scan-root `"$scanRoot`""

function Find-One($property, $value, [int]$seconds = 30) {
    $byProcess = New-Object Windows.Automation.PropertyCondition ([Windows.Automation.AutomationElement]::ProcessIdProperty), $app.Id
    $condition = New-Object Windows.Automation.PropertyCondition $property, $value
    $end = (Get-Date).AddSeconds($seconds)
    do {
        foreach ($window in [Windows.Automation.AutomationElement]::RootElement.FindAll('Children', $byProcess)) {
            $found = $window.FindFirst('Descendants', $condition)
            if ($found) { return $found }
        }
        Start-Sleep -Milliseconds 200
    } while ((Get-Date) -lt $end)
    throw "not found: $value"
}
function Find-Id($id) { Find-One ([Windows.Automation.AutomationElement]::AutomationIdProperty) $id }
function Find-Name($name) { Find-One ([Windows.Automation.AutomationElement]::NameProperty) $name }
function Invoke-Id($id) { (Find-Id $id).GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke() }
function Invoke-Name($name) {
    $named = New-Object Windows.Automation.PropertyCondition ([Windows.Automation.AutomationElement]::NameProperty), $name
    $invokable = New-Object Windows.Automation.PropertyCondition ([Windows.Automation.AutomationElement]::IsInvokePatternAvailableProperty), $true
    $window = [Windows.Automation.AutomationElement]::RootElement.FindFirst('Children',
        (New-Object Windows.Automation.PropertyCondition ([Windows.Automation.AutomationElement]::ProcessIdProperty), $app.Id))
    $end = (Get-Date).AddSeconds(10)
    do {
        $button = $window.FindFirst('Descendants', (New-Object Windows.Automation.AndCondition $named, $invokable))
        if (-not $button) { Start-Sleep -Milliseconds 200 }
    } while (-not $button -and (Get-Date) -lt $end)
    if (-not $button) { throw "button not found: $name" }
    $button.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()
}
function Select-Combo($id, $item) {
    $combo = Find-Id $id
    $combo.GetCurrentPattern([Windows.Automation.ExpandCollapsePattern]::Pattern).Expand()
    $type = New-Object Windows.Automation.PropertyCondition ([Windows.Automation.AutomationElement]::ControlTypeProperty), ([Windows.Automation.ControlType]::ListItem)
    $named = New-Object Windows.Automation.PropertyCondition ([Windows.Automation.AutomationElement]::NameProperty), $item
    $both = New-Object Windows.Automation.AndCondition $type, $named
    $end = (Get-Date).AddSeconds(10)
    do {
        $option = $combo.FindFirst('Descendants', $both)
        if (-not $option) { Start-Sleep -Milliseconds 200 }
    } while (-not $option -and (Get-Date) -lt $end)
    if (-not $option) { throw "option not found: $item" }
    $option.GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern).Select()
}
function Assert-Setting($name, $expected) {
    $end = (Get-Date).AddSeconds(10)
    do {
        if ((Test-Path $settings) -and (Get-Content $settings -Raw | ConvertFrom-Json).$name -eq $expected) { "ok  $name = $expected"; return }
        Start-Sleep -Milliseconds 200
    } while ((Get-Date) -lt $end)
    throw "setting $name is not $expected; file: $((Get-Content $settings -Raw) -replace '\s+', ' ')"
}

function Set-Value($id, $text) { (Find-Id $id).GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).SetValue($text) }
function Toggle-Name($name) {
    $type = New-Object Windows.Automation.PropertyCondition ([Windows.Automation.AutomationElement]::ControlTypeProperty), ([Windows.Automation.ControlType]::CheckBox)
    $named = New-Object Windows.Automation.PropertyCondition ([Windows.Automation.AutomationElement]::NameProperty), $name
    $window = [Windows.Automation.AutomationElement]::RootElement.FindFirst('Children',
        (New-Object Windows.Automation.PropertyCondition ([Windows.Automation.AutomationElement]::ProcessIdProperty), $app.Id))
    $box = $window.FindFirst('Descendants', (New-Object Windows.Automation.AndCondition $type, $named))
    if (-not $box) { throw "checkbox not found: $name" }
    $box.GetCurrentPattern([Windows.Automation.TogglePattern]::Pattern).Toggle()
}
function Assert-Name($id, $pattern) {
    $end = (Get-Date).AddSeconds(10)
    do {
        $name = (Find-Id $id).Current.Name
        if ($name -like $pattern) { return }
        Start-Sleep -Milliseconds 200
    } while ((Get-Date) -lt $end)
    throw "$id shows '$name', expected '$pattern'"
}
function Get-Ticked($id) { (Find-Id $id).GetCurrentPattern([Windows.Automation.TogglePattern]::Pattern).Current.ToggleState -eq 'On' }
function Switch-Box($id) { (Find-Id $id).GetCurrentPattern([Windows.Automation.TogglePattern]::Pattern).Toggle() }
function Measure-App {
    $app.Refresh()
    $windows = [Windows.Automation.AutomationElement]::RootElement.FindAll('Children',
        (New-Object Windows.Automation.PropertyCondition ([Windows.Automation.AutomationElement]::ProcessIdProperty), $app.Id)).Count
    [pscustomobject]@{ MB = [math]::Round($app.PrivateMemorySize64 / 1MB); Handles = $app.HandleCount; Windows = $windows }
}
function Assert-Disabled($id) { if ((Find-Id $id).Current.IsEnabled) { throw "$id should be disabled" } }
function Assert-Gone($id) {
    $end = (Get-Date).AddSeconds(10)
    do {
        try { $null = Find-One ([Windows.Automation.AutomationElement]::AutomationIdProperty) $id 0 } catch { return }
        Start-Sleep -Milliseconds 200
    } while ((Get-Date) -lt $end)
    throw "$id is still shown"
}
# Real key presses go to whatever window is in front, so only send them to the app.
function Test-InFront {
    $app.Refresh()
    [void][Foreground]::SetForegroundWindow($app.MainWindowHandle)
    Start-Sleep -Milliseconds 200
    [Foreground]::GetForegroundWindow() -eq $app.MainWindowHandle
}
function Send-Key($keys) {
    $app.Refresh()
    if ([Foreground]::GetForegroundWindow() -ne $app.MainWindowHandle) { throw "app is not in front; did not send $keys" }
    [Windows.Forms.SendKeys]::SendWait($keys)
    Start-Sleep -Milliseconds 300
}
# Reads this PC only. The buttons that open Windows settings are never pressed.
function Test-Cockpit {
    Invoke-Id 'Nav_Security'
    $null = Find-Id 'Cockpit_HubProtection'
    Invoke-Id 'Cockpit_Refresh'
    # The button is disabled while reading; the checks must be reachable again afterwards.
    Start-Sleep -Milliseconds 500
    $end = (Get-Date).AddSeconds(30)
    while (-not (Find-Id 'Cockpit_Refresh').Current.IsEnabled) {
        if ((Get-Date) -gt $end) { throw 'refresh did not finish' }
        Start-Sleep -Milliseconds 200
    }
    Start-Sleep -Seconds 1
    Invoke-Id 'Cockpit_HubProtection'
    $null = Find-Id 'Cockpit_firewall'
    Invoke-Id 'Cockpit_Back'
    $null = Find-Id 'Cockpit_HubProtection'
}
function Complete-Operation($expected) {
    Assert-Name 'Overlay_Summary' "*$expected*"
    Invoke-Id 'Overlay_Confirm'
    Assert-Name 'Overlay_Summary' "*$expected*"
    Invoke-Id 'Overlay_Close'
}
# Under --scan-root the dialog offers real confirmation strictly inside the throwaway folder; cancel to leave fixtures untouched.
function Cancel-Confirm($expected) {
    Assert-Name 'Overlay_Summary' "*$expected*"
    $null = Find-Id 'Overlay_Confirm'
    Invoke-Id 'Overlay_Cancel'
}

try {
    Invoke-Id 'Choose_Classic'
    Assert-Setting 'Shell' 'Classic'

    # Classic: check -> large-text report -> confirm -> result
    Invoke-Id 'Classic_Optimize'
    # Needs-administrator leftovers and startup apps must not be ticked for the user.
    if (-not (Get-Ticked 'Row_menu') -or -not (Get-Ticked 'Row_autorun')) { throw 'backable leftovers should start ticked' }
    if ((Get-Ticked 'Row_task') -or (Get-Ticked 'Row_sync')) { throw 'task and startup rows should start unticked' }
    Invoke-Id 'Report_Process'
    Invoke-Id 'Overlay_Cancel'
    Invoke-Id 'Report_Process'
    Complete-Operation '7 items, 5.2 GB'
    'ok  classic report flow'

    # Classic wizard
    Invoke-Id 'Nav_Home'
    Invoke-Id 'Classic_Wizard'
    Invoke-Id 'Wizard_Start'
    Invoke-Id 'Wizard_Clean'
    Assert-Disabled 'Wizard_Disable'
    Invoke-Id 'Wizard_SkipStartup'
    Assert-Name 'Wizard_DoneText' '*5.2 GB*'
    Invoke-Id 'Wizard_Home'
    'ok  wizard flow'

    Test-Cockpit
    'ok  classic security cockpit'

    Invoke-Id 'SwitchShell'
    Assert-Setting 'Shell' 'Simple'
    Test-Cockpit
    'ok  simple security cockpit'

    # Simple: cleanup hub -> junk cleanup -> scan -> tick -> preview. Scanning must leave every file as it was.
    Invoke-Id 'Nav_CleanupHub'
    Invoke-Id 'CleanupHub_Junk'
    $before = Get-Fixtures
    Invoke-Id 'Scan_Start'
    $null = Find-Id 'Work_Preview'
    if (Compare-Object $before (Get-Fixtures)) { throw 'the scan changed a file' }
    Invoke-Id 'Work_Preview'
    Cancel-Confirm '4 items, 8 MB'
    Switch-Box 'Work_Item_dev.npm.cache'
    Invoke-Id 'Work_Preview'
    Cancel-Confirm '5 items, 10 MB'
    'ok  scan and workbench flow'

    # The four sample list pages plus real empty history under --scan-root.
    Invoke-Id 'Nav_Boost'
    Assert-Disabled 'Boost_Apply'
    Switch-Box 'Row_chat'
    Invoke-Id 'Boost_Apply'
    Complete-Operation 'Items: 1'
    Invoke-Id 'Nav_Startup'
    Assert-Disabled 'Startup_Apply'
    Switch-Box 'Row_music'
    Invoke-Id 'Startup_Apply'
    Complete-Operation 'Items: 1'
    Invoke-Id 'Nav_Uninstall'
    Set-Value 'Uninstall_Search' 'video'
    Assert-Gone 'Uninstall_games'
    Invoke-Id 'Uninstall_video'
    Complete-Operation 'Items: 1'
    Invoke-Id 'Nav_More'
    Invoke-Id 'More_Leftovers'
    if (Get-Ticked 'Row_task') { throw 'the leftover that needs an administrator should start unticked' }
    Invoke-Id 'Leftovers_Apply'
    Complete-Operation 'Items: 2'
    Invoke-Id 'Leftovers_BackToMore'
    Invoke-Id 'More_History'
    $null = Find-Id 'History_QuarantineSummary'
    $null = Find-Id 'History_EmptyText'
    Invoke-Id 'Nav_Network'
    $null = Find-Id 'Network_Refresh'
    Invoke-Id 'Nav_Hardware'
    $null = Find-Id 'Hardware_Refresh'
    Invoke-Id 'Hardware_TabStorage'
    Invoke-Id 'Hardware_TabBattery'
    Invoke-Id 'Hardware_TabOverview'
    'ok  speed up, startup, uninstall, leftovers, history, network and hardware'

    # Command center -> plans; balanced stays blocked while offline is required
    Invoke-Id 'Nav_Palette'
    Set-Value 'Palette_Query' 'free 20 GB'
    Invoke-Name 'Compare two plans to free 20 GB'
    $null = Find-Id 'Plans_ApproveConservative'
    Assert-Disabled 'Plans_ApproveBalanced'
    Switch-Box 'Row_dev.npm.cache'
    Assert-Disabled 'Plans_ApproveBalanced'
    Switch-Box 'Plans_Offline'
    Invoke-Id 'Plans_ApproveBalanced'
    Cancel-Confirm '5 items, 10 MB'
    'ok  plan comparison flow'

    # Someone using the PC can take the focus away at any moment: that leaves the checks
    # not run, it does not make them failures.
    if (Test-InFront) {
        try {
            Send-Key '^k'
            $null = Find-Id 'Palette_Query'
            Send-Key '{ESC}'
            Assert-Gone 'Palette_Query'
            Send-Key '^k'
            # Home, Security, CleanupHub, then Cleanup.
            Send-Key '{DOWN}'
            Send-Key '{DOWN}'
            Send-Key '{DOWN}'
            Send-Key '{ENTER}'
            $null = Find-Id 'Work_Preview'
            # Focus starts on Cancel, so a stray Enter must not run anything.
            Invoke-Id 'Nav_Boost'
            if (-not (Get-Ticked 'Row_chat')) { Switch-Box 'Row_chat' }
            Invoke-Id 'Boost_Apply'
            $null = Find-Id 'Overlay_Confirm'
            Start-Sleep -Milliseconds 500
            Send-Key '{ENTER}'
            Assert-Gone 'Overlay_Confirm'
            Assert-Gone 'Overlay_Close'
            Invoke-Id 'Boost_Apply'
            $null = Find-Id 'Overlay_Confirm'
            Start-Sleep -Milliseconds 500
            Send-Key '{ESC}'
            Assert-Gone 'Overlay_Confirm'
            # Open from the keyboard, close, and the focus is back on the button that opened it.
            (Find-Id 'Boost_Apply').SetFocus()
            Send-Key '{ENTER}'
            $null = Find-Id 'Overlay_Confirm'
            Start-Sleep -Milliseconds 500
            Send-Key '{ESC}'
            Assert-Gone 'Overlay_Confirm'
            # Focus is put back just after the dialog goes, so give it a moment.
            $end = (Get-Date).AddSeconds(3)
            do {
                $focused = [Windows.Automation.AutomationElement]::FocusedElement.Current.AutomationId
                if ($focused -ne 'Boost_Apply') { Start-Sleep -Milliseconds 100 }
            } while ($focused -ne 'Boost_Apply' -and (Get-Date) -lt $end)
            if ($focused -ne 'Boost_Apply') { throw "focus went to '$focused' after closing the dialog" }
            'ok  keyboard: Ctrl+K, arrows, Enter, Esc, focus restore'
        }
        catch {
            if ("$_" -notlike 'app is not in front*') { throw }
            $skipped += "keyboard checks: the focus moved to another program part way"
            "SKIPPED $($skipped[-1])"
            # A dialog may still be open, asking or reporting.
            foreach ($id in 'Overlay_Cancel', 'Overlay_Close') { try { Invoke-Id $id } catch { } }
        }
    }
    else {
        $skipped += 'keyboard checks: could not bring the app to the front'
        "SKIPPED $($skipped[-1])"
    }

    if ($Stress) {
        Invoke-Id 'Nav_Settings'
        $slowest = 0
        foreach ($round in 1..25) {
            Select-Combo 'Settings_Interface' 'Classic'
            Assert-Setting 'Shell' 'Classic' | Out-Null
            $watch = [Diagnostics.Stopwatch]::StartNew()
            Invoke-Id 'SwitchShell'
            Assert-Setting 'Shell' 'Simple' | Out-Null
            $null = Find-Id 'Settings_Interface'
            $slowest = [Math]::Max($slowest, $watch.ElapsedMilliseconds)
            Start-Sleep -Milliseconds 300
            if ($round -eq 5) { $early = Measure-App }
        }
        $late = Measure-App
        "stress after 10 switches: $($early.MB) MB, $($early.Handles) handles, $($early.Windows) window(s)"
        "stress after 50 switches: $($late.MB) MB, $($late.Handles) handles, $($late.Windows) window(s)"
        "stress slowest switch: $slowest ms"
        if ($late.Windows -ne 1) { throw 'old windows were left behind' }
    }

    Invoke-Id 'Nav_Settings'
    (Find-Id 'Settings_Effects').GetCurrentPattern([Windows.Automation.TogglePattern]::Pattern).Toggle()
    Assert-Setting 'Effects' $false
    Select-Combo 'Settings_Theme' 'Dark'
    Assert-Setting 'Theme' 'Dark'
    Select-Combo 'Settings_Language' '简体中文'
    Assert-Setting 'Language' 'zh-Hans'
    Select-Combo 'Settings_Interface' '经典'
    Assert-Setting 'Shell' 'Classic'
    (Find-Id 'Settings_LargeText').GetCurrentPattern([Windows.Automation.TogglePattern]::Pattern).Toggle()
    Assert-Setting 'LargeText' $true
    $null = Find-Id 'Settings_LargeText'
    'ok  settings survive rebuilds'

    # The scan outlived the language and interface changes: the list is there without scanning again.
    Invoke-Id 'Nav_CleanupHub'
    Invoke-Id 'CleanupHub_Junk'
    $null = Find-Id 'Report_Process'
    Assert-Gone 'Scan_Start'
    Invoke-Id 'Report_Process'
    $null = Find-Id 'Overlay_Confirm'
    Invoke-Id 'Overlay_Cancel'
    if (Compare-Object $before (Get-Fixtures)) { throw 'the scan changed a file' }
    'ok  scan result survives rebuilds'
    if ($app.HasExited) { throw 'app exited unexpectedly' }
    if ($skipped.Count) { "PARTIAL: $($skipped.Count) check group(s) not run"; $script:partial = $true }
    else { 'PASS' }
}
catch {
    "app exited: $($app.HasExited)"
    if (-not $app.HasExited) {
        foreach ($w in [Windows.Automation.AutomationElement]::RootElement.FindAll('Children', (New-Object Windows.Automation.PropertyCondition ([Windows.Automation.AutomationElement]::ProcessIdProperty), $app.Id))) {
            $w.FindAll('Descendants', [Windows.Automation.Condition]::TrueCondition) | Where-Object { $_.Current.AutomationId } | ForEach-Object { "  $($_.Current.AutomationId)" }
        }
    }
    throw
}
finally {
    if (-not $app.HasExited) { $app.Kill() }
    Remove-Item -Recurse -Force $work
}
if ($partial) { exit 2 }
