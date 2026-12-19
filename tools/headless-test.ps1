# Headless interaction test for DayouDock: starts it, drives it with synthetic mouse messages, captures
# snapshots of its surface, and measures what it costs while idle. Works even when the screen is locked.
# The user's own config.json is backed up and restored.
param([int]$IdleSeconds = 15)
$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [Text.Encoding]::UTF8
$root = (Resolve-Path "$PSScriptRoot\..").Path
$exe = if (Test-Path "$root\dist\DayouDock.exe") { "$root\dist\DayouDock.exe" } else { "$root\src\DayouDock\bin\Release\net10.0-windows\win-x64\DayouDock.exe" }
$out = "$PSScriptRoot\out"
[void][IO.Directory]::CreateDirectory($out)
$dataDir = Join-Path $env:LOCALAPPDATA 'DayouDock'
[void][IO.Directory]::CreateDirectory($dataDir)
$config = Join-Path $dataDir 'config.json'
$log = Join-Path $dataDir 'log.txt'

Add-Type -TypeDefinition @'
using System; using System.Runtime.InteropServices;
public static class TestNative {
    [DllImport("user32.dll")] public static extern uint GetGuiResources(IntPtr process, uint flags);
}
'@

function Invoke-Dock { param([string[]]$DockArgs)
    $p = Start-Process -FilePath $exe -ArgumentList $DockArgs -Wait -PassThru -WindowStyle Hidden
    return $p.ExitCode
}
function Get-Order { param([string]$Path)
    if (-not (Test-Path $Path)) { return "(no config)" }
    return (((Get-Content $Path -Raw | ConvertFrom-Json).Pinned) | ForEach-Object { Split-Path $_.Target -Leaf }) -join ' | '
}

Get-Process DayouDock -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Milliseconds 400
$backup = $null
if (Test-Path $config) { $backup = [IO.File]::ReadAllText($config) }
if (Test-Path $log) { Remove-Item $log }
# First run (empty pinned list, never marked done) => default apps are detected; "always visible" keeps the test independent of the desktop.
'{"Version":1,"ShowMode":"Always","IconSize":64,"Magnification":1.6,"ShowRunningApps":true,"FirstRunDone":false,"Pinned":[]}' | Set-Content -Encoding UTF8 $config

try {
    $sw = [Diagnostics.Stopwatch]::StartNew()
    Start-Process -FilePath $exe
    $proc = $null
    while ($sw.ElapsedMilliseconds -lt 20000) {
        $proc = Get-Process DayouDock -ErrorAction SilentlyContinue | Select-Object -First 1
        if ($proc -and (Test-Path $log) -and (Select-String -Path $log -Pattern 'ready in' -Quiet)) { break }
        Start-Sleep -Milliseconds 50
    }
    "startup: $($sw.ElapsedMilliseconds) ms until the dock reported 'started'"
    Start-Sleep -Milliseconds 3500

    [void](Invoke-Dock @('--snapshot', "$out\t1-rest"))
    [void](Invoke-Dock @('--poke', 'move:280,128', 'wait:900'))
    [void](Invoke-Dock @('--snapshot', "$out\t2-hover"))
    [void](Invoke-Dock @('--poke', 'down:280,128', 'move:300,128', 'wait:80', 'move:360,128', 'wait:80', 'move:412,128', 'wait:500'))
    [void](Invoke-Dock @('--snapshot', "$out\t3-drag"))
    [void](Invoke-Dock @('--poke', 'up:412,128', 'wait:800'))
    [void](Invoke-Dock @('--snapshot', "$out\t4-after-drag"))
    "pinned order after the drag: " + (Get-Order $config)

    [void](Invoke-Dock @('--poke', 'leave', 'wait:1500'))
    $proc.Refresh()
    $cpu0 = $proc.TotalProcessorTime
    Start-Sleep -Seconds $IdleSeconds
    $proc.Refresh()
    $cpu1 = $proc.TotalProcessorTime
    $gdi = [TestNative]::GetGuiResources($proc.Handle, 0)
    $user = [TestNative]::GetGuiResources($proc.Handle, 1)
    "idle over $IdleSeconds s: cpu delta = $([math]::Round(($cpu1 - $cpu0).TotalMilliseconds)) ms, private = $([math]::Round($proc.PrivateMemorySize64 / 1MB, 1)) MB, working set = $([math]::Round($proc.WorkingSet64 / 1MB, 1)) MB, threads = $($proc.Threads.Count), handles = $($proc.HandleCount), gdi = $gdi, user = $user"
    [void](Invoke-Dock @('--snapshot', "$out\t5-rest"))
    "--- dock log ---"
    Get-Content $log
}
finally {
    Get-Process DayouDock -ErrorAction SilentlyContinue | Stop-Process -Force
    if ($null -ne $backup) { [IO.File]::WriteAllText($config, $backup) } elseif (Test-Path $config) { Remove-Item $config }
}
