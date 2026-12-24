# Interaction test for the "add apps" sheet, on the published build. Drives the sheet with synthetic mouse messages,
# takes pictures of it, and checks that pinning lands in the configuration. The dock runs with a configuration of the
# test's own; the user's is never touched (see test-config.ps1).
# The sheet really appears on screen for a few seconds; no real mouse or keyboard input is injected.
param([int]$SettleMs = 3500, [string]$Exe = '', [switch]$Always)
$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [Text.Encoding]::UTF8
$root = (Resolve-Path "$PSScriptRoot\..").Path
if (-not $Exe) { $Exe = if (Test-Path "$root\dist\DayouDock.exe") { "$root\dist\DayouDock.exe" } else { "$root\src\DayouDock\bin\Release\net10.0-windows\win-x64\DayouDock.exe" } }
$out = "$PSScriptRoot\out"
[void][IO.Directory]::CreateDirectory($out)
Get-ChildItem $out -Filter 'p[0-9]-*.png' -ErrorAction SilentlyContinue | Remove-Item
. "$PSScriptRoot\test-config.ps1"
Assert-UserAway -Always:$Always
# Nothing kept yet, and not a first run (which would show the welcome balloon): the test keeps the first app itself.
'{"Version":1,"ShowMode":"Always","IconSize":64,"Magnification":1.6,"FirstRunDone":true,"Pinned":[]}' | Set-Content -Encoding UTF8 $config

Add-Type -TypeDefinition @'
using System; using System.Runtime.InteropServices;
public static class SheetNative {
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr FindWindowW(string cls, string title);
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
}
'@

function Invoke-Dock { param([string[]]$DockArgs)
    $p = Start-Process -FilePath $Exe -ArgumentList $DockArgs -Wait -PassThru -WindowStyle Hidden
    if ($p.ExitCode -ne 0) { "   (diagnostics exit code $($p.ExitCode): see $(Join-Path $env:TEMP 'glassdock-diagnostics.log'))" }
}
function Test-SheetShown {
    $h = [SheetNative]::FindWindowW('DayouDock.LayeredWindow', 'DayouDock.Picker')
    return ($h -ne [IntPtr]::Zero -and [SheetNative]::IsWindowVisible($h))
}
function Get-Pinned { param([string]$Path)
    if (-not (Test-Path $Path)) { return @() }
    return @((Get-Content $Path -Raw | ConvertFrom-Json).Pinned | ForEach-Object { $_.Target })
}

Get-Process DayouDock -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Milliseconds 400

try {
    $sw = [Diagnostics.Stopwatch]::StartNew()
    # The sheet normally closes when the pointer leaves it; the test drives it with messages, so ask it to stay put.
    $env:GLASSDOCK_TEST_HOLD = '1'
    Start-Process -FilePath $Exe
    Remove-Item Env:GLASSDOCK_TEST_HOLD
    $ready = $false
    while ($sw.ElapsedMilliseconds -lt 20000) {
        if ((Test-Path $log) -and (Select-String -Path $log -Pattern 'ready in' -Quiet)) { $ready = $true; break }
        Start-Sleep -Milliseconds 50
    }
    "dock started: $ready"
    Start-Sleep -Milliseconds 2500
    $before = Get-Pinned $config

    $p = { param([string]$Name) "psnap:$out\$Name" }
    # The early pictures show how quickly what is in view is complete: the first opening has to read the app list
    # first (and its log line says how long that took); the second opening should look finished at once.
    Invoke-Dock @('--poke', 'picker', 'wait:1300', (& $p 'p0-first-open'),
        "wait:$SettleMs", (& $p 'p1-open'),
        'pmove:150,175', 'wait:150', (& $p 'p2-hover'),
        'pdown:150,175', 'pup:150,175', 'wait:250', (& $p 'p3-pinned'),
        'pwheel:-360', 'wait:800', (& $p 'p4-scrolled'))
    "sheet shown after the sequence: $(Test-SheetShown)"
    $after = Get-Pinned $config
    $added = @($after | Where-Object { $before -notcontains $_ })
    "pinned before: $($before.Count), after: $($after.Count); added by the click: $($added -join ' | ')"

    # The search field: its own window lies above the sheet; what it says cuts the list down to the apps it is found in.
    $field = [SheetNative]::FindWindowW('DayouDock.Search', 'DayouDock.Search')
    "the search field is shown above the sheet: $($field -ne [IntPtr]::Zero -and [SheetNative]::IsWindowVisible($field))   (expected True)"
    Invoke-Dock @('--poke', 'ptype:sap', 'wait:800', (& $p 'p7-search'))
    $found = (Select-String -Path $log -Pattern "looking for 'sap': (\d+) of (\d+)" | Select-Object -Last 1)
    "looking for 'sap': $($found.Line -replace '^.*app sheet: ', '')   (expected: some of all, on this machine)"
    Invoke-Dock @('--poke', 'ptype:zzzzq', 'wait:600')
    $found = (Select-String -Path $log -Pattern "looking for 'zzzzq': (\d+) of" | Select-Object -Last 1)
    "looking for what no app has: $($found.Line -replace '^.*app sheet: ', '')   (expected: 0 of all)"
    Invoke-Dock @('--poke', 'ptype:', 'wait:600', 'pletter:Q', 'wait:700', (& $p 'p8-letter-q'))
    $jump = (Select-String -Path $log -Pattern "to the letter 'Q'" | Select-Object -Last 1)
    "a letter of the index: $($jump.Line -replace '^.*app sheet: ', '')   (expected: the first app under Q, a scroll target above 0)"
    Invoke-Dock @('--poke', 'ptype:', 'wait:400')

    Invoke-Dock @('--poke', 'prclick:20,20', 'wait:900')
    "sheet shown after a right-click: $(Test-SheetShown)   (expected False)"

    Invoke-Dock @('--poke', 'picker', 'wait:250', (& $p 'p6-reopened-250ms'), 'wait:3000', (& $p 'p5-reopened'), 'prclick:20,20', 'wait:900')
    "sheet shown after reopening and a right-click: $(Test-SheetShown)   (expected False)"

    # Second pass without the hold: the sheet must dismiss itself once the pointer has left it.
    Get-Process DayouDock -ErrorAction SilentlyContinue | Stop-Process -Force
    Start-Sleep -Milliseconds 500
    Start-Process -FilePath $Exe
    $ready = $false
    $sw.Restart()
    while ($sw.ElapsedMilliseconds -lt 20000) {
        # The dock keeps the previous run's log as log.previous.txt and starts a fresh log.txt: the new run's line is the only one.
        if ((Test-Path $log) -and (Select-String -Path $log -Pattern 'ready in' -Quiet)) { $ready = $true; break }
        Start-Sleep -Milliseconds 50
    }
    "dock restarted: $ready"
    Start-Sleep -Milliseconds 2500
    Invoke-Dock @('--poke', 'picker', 'wait:2500', 'pmove:150,175', 'pleave', 'wait:1200')
    "sheet shown after the pointer left: $(Test-SheetShown)   (expected False)"
    "--- dock log (sheet) ---"
    Get-Content $log | Select-String -Pattern 'app sheet|ERROR|WARN' | ForEach-Object { $_.Line } | ForEach-Object { $_.Substring(0, [Math]::Min(200, $_.Length)) }
}
finally {
    Restore-UserDock
}
