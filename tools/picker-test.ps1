# Interaction test for the "add apps" sheet, on the published build. Drives the sheet with synthetic mouse messages,
# takes pictures of it, checks that pinning lands in config.json, then puts the user's config back.
# The sheet really appears on screen for a few seconds; no real mouse or keyboard input is injected.
param([int]$SettleMs = 3500, [string]$Exe = '')
$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [Text.Encoding]::UTF8
$root = (Resolve-Path "$PSScriptRoot\..").Path
if (-not $Exe) { $Exe = if (Test-Path "$root\dist\DayouDock.exe") { "$root\dist\DayouDock.exe" } else { "$root\src\DayouDock\bin\Release\net10.0-windows\win-x64\DayouDock.exe" } }
$out = "$PSScriptRoot\out"
[void][IO.Directory]::CreateDirectory($out)
Get-ChildItem $out -Filter 'p[0-9]-*.png' -ErrorAction SilentlyContinue | Remove-Item
$dataDir = Join-Path $env:LOCALAPPDATA 'DayouDock'
$config = Join-Path $dataDir 'config.json'
$log = Join-Path $dataDir 'log.txt'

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
$backup = $null
if (Test-Path $config) { $backup = [IO.File]::ReadAllText($config) }
if (Test-Path $log) { Remove-Item $log }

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
        if (@(Select-String -Path $log -Pattern 'ready in').Count -ge 2) { $ready = $true; break }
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
    Get-Process DayouDock -ErrorAction SilentlyContinue | Stop-Process -Force
    if ($null -ne $backup) { [IO.File]::WriteAllText($config, $backup) } elseif (Test-Path $config) { Remove-Item $config }
}
