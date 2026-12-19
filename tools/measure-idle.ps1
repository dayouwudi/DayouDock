# Idle-cost measurement that does not depend on where the mouse is: the dock runs with edge hiding
# (so nothing is drawn unless asked) and is never touched. Reports CPU time and memory over the window.
param([int]$Seconds = 30, [string]$Exe = '', [int]$IconSize = 64, [switch]$NoRunningApps)
$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [Text.Encoding]::UTF8
$root = (Resolve-Path "$PSScriptRoot\..").Path
if (-not $Exe) { $Exe = if (Test-Path "$root\dist\DayouDock.exe") { "$root\dist\DayouDock.exe" } else { "$root\src\DayouDock\bin\Release\net10.0-windows\win-x64\DayouDock.exe" } }
$dataDir = Join-Path $env:LOCALAPPDATA 'DayouDock'
[void][IO.Directory]::CreateDirectory($dataDir)
$config = Join-Path $dataDir 'config.json'
$log = Join-Path $dataDir 'log.txt'

Add-Type -TypeDefinition @'
using System; using System.Runtime.InteropServices;
public static class MeasureNative {
    [DllImport("user32.dll")] public static extern uint GetGuiResources(IntPtr process, uint flags);
}
'@

Get-Process DayouDock -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Milliseconds 400
$backup = $null
if (Test-Path $config) { $backup = [IO.File]::ReadAllText($config) }
if (Test-Path $log) { Remove-Item $log }
# Edge hiding keeps the dock hidden and untouched for the whole measurement.
$runningApps = if ($NoRunningApps) { 'false' } else { 'true' }
"{`"Version`":1,`"ShowMode`":`"AutoHide`",`"IconSize`":$IconSize,`"Magnification`":1.6,`"ShowRunningApps`":$runningApps,`"FirstRunDone`":false,`"Pinned`":[]}" | Set-Content -Encoding UTF8 $config

try {
    $p = Start-Process -FilePath $exe -PassThru
    Start-Sleep -Seconds 5          # entrance, icon loading and the one-time memory trim
    $p.Refresh()
    $cpu0 = $p.TotalProcessorTime
    $t0 = Get-Date
    Start-Sleep -Seconds $Seconds
    $p.Refresh()
    $cpu1 = $p.TotalProcessorTime
    $elapsed = ((Get-Date) - $t0).TotalSeconds
    $gdi = [MeasureNative]::GetGuiResources($p.Handle, 0)
    $user = [MeasureNative]::GetGuiResources($p.Handle, 1)
    "idle over $([math]::Round($elapsed,1)) s: cpu = $([math]::Round(($cpu1 - $cpu0).TotalMilliseconds)) ms ($([math]::Round(($cpu1 - $cpu0).TotalSeconds / $elapsed * 100, 2)) % of one core)"
    "memory: private = $([math]::Round($p.PrivateMemorySize64 / 1MB, 1)) MB, working set = $([math]::Round($p.WorkingSet64 / 1MB, 1)) MB, threads = $($p.Threads.Count), handles = $($p.HandleCount), gdi objects = $gdi, user objects = $user"
    "--- dock log ---"
    Get-Content $log | Select-String -Pattern 'ready in|ERROR|WARN|snapshot'
}
finally {
    Get-Process DayouDock -ErrorAction SilentlyContinue | Stop-Process -Force
    if ($null -ne $backup) { [IO.File]::WriteAllText($config, $backup) } elseif (Test-Path $config) { Remove-Item $config }
}
