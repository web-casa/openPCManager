# Clicks through first launch, interface switching and language switching with
# Windows UI Automation. Uses a throwaway settings file; real settings are untouched.
param([Parameter(Mandatory)][string]$Exe)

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

$work = Join-Path $env:TEMP ('openpcmanager-smoke-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory $work | Out-Null
$settings = Join-Path $work 'settings.json'
$app = Start-Process $Exe -PassThru -ArgumentList "--settings `"$settings`" --lang en"

function Find-One($property, $value, [int]$seconds = 15) {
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
    throw "setting $name is not $expected"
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
function Complete-Operation($expected) {
    Assert-Name 'Overlay_Summary' "*$expected*"
    Invoke-Id 'Overlay_Confirm'
    Assert-Name 'Overlay_Summary' "*$expected*"
    Invoke-Id 'Overlay_Close'
}

try {
    Invoke-Id 'Choose_Classic'
    Assert-Setting 'Shell' 'Classic'

    # Classic: check -> large-text report -> confirm -> result
    Invoke-Id 'Classic_Optimize'
    Invoke-Id 'Report_Process'
    Invoke-Id 'Overlay_Cancel'
    Invoke-Id 'Report_Process'
    Complete-Operation '5.2 GB'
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

    Invoke-Id 'SwitchShell'
    Assert-Setting 'Shell' 'Simple'

    # Simple: workbench -> preview -> confirm -> result
    Invoke-Id 'Nav_Cleanup'
    Invoke-Id 'Work_Preview'
    Complete-Operation '5.2 GB'
    'ok  workbench flow'

    # Command center -> plans; balanced stays blocked while offline is required
    Invoke-Id 'Nav_Palette'
    Set-Value 'Palette_Query' 'free 20 GB'
    Invoke-Name 'Conservative plan: 5.2 GB'
    $null = Find-Id 'Plans_ApproveConservative'
    Assert-Disabled 'Plans_ApproveBalanced'
    Toggle-Name 'npm cache'
    Assert-Disabled 'Plans_ApproveBalanced'
    Toggle-Name 'I need to work offline'
    Invoke-Id 'Plans_ApproveBalanced'
    Complete-Operation '9 GB'
    'ok  plan comparison flow'

    if (Test-InFront) {
        Send-Key '^k'
        $null = Find-Id 'Palette_Query'
        Send-Key '{ESC}'
        Assert-Gone 'Palette_Query'
        Send-Key '^k'
        Send-Key '{DOWN}'
        Send-Key '{ENTER}'
        $null = Find-Id 'Work_Preview'
        # Focus starts on Cancel, so a stray Enter must not run anything.
        Invoke-Id 'Work_Preview'
        $null = Find-Id 'Overlay_Confirm'
        Start-Sleep -Milliseconds 500
        Send-Key '{ENTER}'
        Assert-Gone 'Overlay_Confirm'
        Assert-Gone 'Overlay_Close'
        Invoke-Id 'Work_Preview'
        $null = Find-Id 'Overlay_Confirm'
        Start-Sleep -Milliseconds 500
        Send-Key '{ESC}'
        Assert-Gone 'Overlay_Confirm'
        'ok  keyboard: Ctrl+K, arrows, Enter, Esc'
    }
    else {
        'SKIPPED keyboard checks: could not bring the app to the front'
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
    if ($app.HasExited) { throw 'app exited unexpectedly' }
    'PASS'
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
