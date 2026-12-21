# Interaction test for the "more apps" entry and its sheet, on the published build. Starts the dock with a small known
# configuration of the test's own, drives the dock and the sheets with synthetic mouse and key messages, checks that
# configuration after each step and takes pictures. The user's own configuration is never touched (see test-config.ps1).
# The Notepad the test starts is closed again (only that process).
param([string]$Exe = '', [switch]$Always)
$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [Text.Encoding]::UTF8
$root = (Resolve-Path "$PSScriptRoot\..").Path
if (-not $Exe) { $Exe = if (Test-Path "$root\dist\DayouDock.exe") { "$root\dist\DayouDock.exe" } else { "$root\src\DayouDock\bin\Release\net10.0-windows\win-x64\DayouDock.exe" } }
$out = "$PSScriptRoot\out"
[void][IO.Directory]::CreateDirectory($out)
Get-ChildItem $out -Filter 'm[0-9]-*.png' -ErrorAction SilentlyContinue | Remove-Item
. "$PSScriptRoot\test-config.ps1"
Assert-UserAway -Always:$Always

Add-Type -TypeDefinition @'
using System; using System.Runtime.InteropServices;
public static class MoreTestNative {
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr FindWindowW(string cls, string title);
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] public static extern IntPtr SetThreadDpiAwarenessContext(IntPtr context);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT rect);
    [StructLayout(LayoutKind.Sequential)] public struct RECT { public int Left, Top, Right, Bottom; }
}
'@

function Invoke-Dock { param([string[]]$DockArgs)
    $p = Start-Process -FilePath $Exe -ArgumentList $DockArgs -Wait -PassThru -WindowStyle Hidden
    if ($p.ExitCode -ne 0) { "   (diagnostics exit code $($p.ExitCode): see $(Join-Path $env:TEMP 'glassdock-diagnostics.log'))" }
}
function Test-SheetShown {
    $h = [MoreTestNative]::FindWindowW('DayouDock.LayeredWindow', 'DayouDock.Picker')
    return ($h -ne [IntPtr]::Zero -and [MoreTestNative]::IsWindowVisible($h))
}
function Get-Groups { param([string]$Path)
    return @((Get-Content $Path -Raw | ConvertFrom-Json).Pinned | ForEach-Object { '{0}={1}' -f (Split-Path $_.Target -Leaf), $_.Group })
}
function Start-Dock {
    Get-Process DayouDock -ErrorAction SilentlyContinue | Stop-Process -Force
    Start-Sleep -Milliseconds 500
    Remove-Item $log -ErrorAction SilentlyContinue
    $env:GLASSDOCK_TEST_HOLD = '1'
    Start-Process -FilePath $Exe
    Remove-Item Env:GLASSDOCK_TEST_HOLD
    $sw = [Diagnostics.Stopwatch]::StartNew()
    while ($sw.ElapsedMilliseconds -lt 20000) {
        if ((Test-Path $log) -and (Select-String -Path $log -Pattern 'ready in' -Quiet)) { break }
        Start-Sleep -Milliseconds 50
    }
    "dock started: $($sw.ElapsedMilliseconds -lt 20000)"
    Start-Sleep -Milliseconds 2500
}
function Close-NewNotepads($before) {
    Start-Sleep -Milliseconds 1800
    $fresh = @(Get-Process Notepad -ErrorAction SilentlyContinue | Where-Object { $before -notcontains $_.Id })
    foreach ($p in $fresh) { [void]$p.CloseMainWindow() }
    if ($fresh.Count -gt 0) { Start-Sleep -Milliseconds 1200 }
    foreach ($p in $fresh) { if (-not $p.HasExited) { $p.Kill() } }
    "notepad started by the test: $($fresh.Count) process(es), closed again"
}

try {
    # Explorer and Calculator on the dock; Notepad and Settings in "more apps"; running apps not shown.
    '{"Version":1,"Edge":"Bottom","ShowMode":"Always","IconSize":64,"Magnification":1.6,"ShowRunningApps":false,"FirstRunDone":true,"Pinned":[' +
        '{"Target":"C:\\WINDOWS\\explorer.exe","Name":"Explorer"},' +
        '{"Target":"C:\\WINDOWS\\system32\\notepad.exe","Name":null,"Group":"More"},' +
        '{"Target":"ms-settings:","Name":"Settings","Group":"More"},' +
        '{"Target":"shell:AppsFolder\\Microsoft.WindowsCalculator_8wekyb3d8bbwe!App","Name":"Calculator"}]}' | Set-Content -Encoding UTF8 $config
    Start-Dock
    $p = { param([string]$Name) "psnap:$out\$Name" }

    [void](Invoke-Dock @('--snapshot', "$out\m0-dock"))
    "config at start: $((Get-Groups $config) -join ' | ')"

    # The sheet of kept apps.
    Invoke-Dock @('--poke', 'more', 'wait:2000', (& $p 'm1-more'))
    "more sheet shown: $(Test-SheetShown)   (expected True)"
    "   config: $((Get-Groups $config) -join ' | ')"
    Invoke-Dock @('--poke', 'prclick:20,20', 'wait:900')
    "more sheet after a right-click beside the tiles: $(Test-SheetShown)   (expected False)"

    # A click opens the app and closes the sheet.
    $notepads = @(Get-Process Notepad -ErrorAction SilentlyContinue | ForEach-Object { $_.Id })
    Invoke-Dock @('--poke', 'more', 'wait:1500', 'pdown:152,165', 'pup:152,165', 'wait:700')
    "sheet shown after a click on Notepad: $(Test-SheetShown)   (expected False)"
    Close-NewNotepads $notepads

    # The menu of a kept app: down + enter picks its first item, "put it on the dock".
    Invoke-Dock @('--poke', 'more', 'wait:1500', 'prclick:280,165', 'wait:600', 'key:0x28', 'wait:200', 'key:0x0D', 'wait:800', (& $p 'm2-after-menu'))
    $groups = Get-Groups $config
    "after the tile menu's first item: sheet shown $(Test-SheetShown) (expected True); config: $($groups -join ' | ')"
    Invoke-Dock @('--poke', 'prclick:20,20', 'wait:900')
    [void](Invoke-Dock @('--snapshot', "$out\m3-dock"))

    # The adding sheet: a right-click on a tile keeps that app in "more apps" (5th tile of the first row).
    Invoke-Dock @('--poke', 'picker', 'wait:6000', 'prclick:662,165', 'wait:700', (& $p 'm4-added'), 'prclick:20,20', 'wait:900')
    $groups = Get-Groups $config
    "after a right-click in the adding sheet: kept in more apps: $(@($groups | Where-Object { $_ -like '*=More' }).Count)   (expected 2: Notepad and the one just added; Settings moved to the dock above)"
    "sheet shown: $(Test-SheetShown)   (expected False)"
    Start-Sleep -Milliseconds 3500   # let the sheet's memory trim finish before the dock is driven again
    [void](Invoke-Dock @('--snapshot', "$out\m3b-dock"))

    # Icon centres in the dock window, in dip from the dock's own numbers (shadow margin 20, plate side pad 22, icons 64
    # with gaps of 11) scaled by what the dock logged for this screen; icon rows sit 55 dip above the window's bottom edge.
    $scale = 1.0
    $m = Select-String -Path $log -Pattern ' dpi ([0-9.]+),' | Select-Object -First 1
    if ($m) { $scale = [double]$m.Matches[0].Groups[1].Value }
    function Px($dip) { [int][Math]::Round($dip * $scale) }
    function Center($index) { (Px 20) + (Px 22) + $index * ((Px 64) + (Px 11)) + [int]((Px 64) / 2) }
    $dockRect = New-Object MoreTestNative+RECT
    [void][MoreTestNative]::SetThreadDpiAwarenessContext([IntPtr](-4))   # physical pixels from here on, whatever the scaling
    [void][MoreTestNative]::GetWindowRect([MoreTestNative]::FindWindowW('DayouDock.LayeredWindow', 'DayouDock'), [ref]$dockRect)
    $rowY = ($dockRect.Bottom - $dockRect.Top) - (Px 55)
    "icon row at y=$rowY px, the first icon's centre at x=$(Center 0) px, scale $scale"
    $onDock = @(Get-Groups $config | Where-Object { $_ -notlike '*=More' }).Count
    $moreX = Center $onDock     # the "more apps" icon closes the dock's icons: Explorer, Calculator, Settings

    # Dragging a dock icon onto the "more apps" icon keeps it there; the icon itself does not drag.
    $x0 = Center 0
    Invoke-Dock @('--poke', "down:$x0,$rowY", "move:$($x0 + 20),$rowY", 'wait:80', "move:$($x0 + (Px 70)),$rowY", 'wait:80', "move:$moreX,$rowY", 'wait:400', "up:$moreX,$rowY", 'wait:900')
    "config after dragging the first icon onto the more-apps icon: $((Get-Groups $config) -join ' | ')"
    $moreX = Center ($onDock - 1)
    Invoke-Dock @('--poke', "down:$moreX,$rowY", "move:$moreX,$($rowY - (Px 40))", 'wait:120', "move:$moreX,$($rowY - (Px 90))", 'wait:300', "up:$moreX,$($rowY - (Px 90))", 'wait:600')
    "config after trying to drag the more-apps icon away: $((Get-Groups $config) -join ' | ')   (expected unchanged)"
    Invoke-Dock @('--poke', "move:$moreX,$rowY", "down:$moreX,$rowY", "up:$moreX,$rowY", 'wait:1500')
    "sheet shown after a click on the more-apps icon: $(Test-SheetShown)   (expected True)"
    Invoke-Dock @('--poke', 'prclick:20,20', 'wait:900')

    "--- dock windows (front first) ---"
    & $Exe --poke zorder | Select-String -Pattern 'DayouDock|Progman|WorkerW' | ForEach-Object { $_.Line } | Select-Object -First 8
    "--- dock log (last 45 lines) ---"
    Get-Content $log -Tail 45 | ForEach-Object { $_.Substring(0, [Math]::Min(170, $_.Length)) }
}
finally {
    Restore-UserDock
}
