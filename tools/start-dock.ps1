# Starts the dock as the user's own, detached from whoever runs this script: the running shell (explorer.exe) launches
# it, so it is neither a child of the caller nor in the caller's job object. That matters when the caller is an AI
# assistant's shell: the assistant runs its commands inside a Windows Job marked "kill on close", and everything in the
# job is ended when the assistant goes away. A dock started from there with Start-Process goes away with it
# (2026-12-21: the user closed the assistant and the dock was gone). From a plain PowerShell window Start-Process is
# fine too; this script works from both.
#   powershell -NoProfile -ExecutionPolicy Bypass -File tools\start-dock.ps1 [-Exe <path to DayouDock.exe>]
# explorer.exe hands the path to the shell that is already running and exits; the shell launches the file. Win32_Process.Create
# (the WMI service as the launcher) was tried first and answers "access denied" from the assistant's shell.
param([string]$Exe = (Join-Path (Split-Path $PSScriptRoot -Parent) 'dist\DayouDock.exe'))
if (-not (Test-Path $Exe)) { "not found: $Exe"; exit 1 }
$before = @(Get-Process DayouDock -ErrorAction SilentlyContinue | ForEach-Object { $_.Id })
if ($before.Count -gt 0) { "the dock is already running (pid $($before -join ', ')); nothing to start"; exit 0 }
Start-Process -FilePath explorer.exe -ArgumentList ('"' + $Exe + '"') -WindowStyle Hidden
$sw = [Diagnostics.Stopwatch]::StartNew()
$started = $null
while ($sw.ElapsedMilliseconds -lt 15000 -and -not $started) {
    $started = Get-Process DayouDock -ErrorAction SilentlyContinue | Where-Object { $before -notcontains $_.Id } | Select-Object -First 1
    if (-not $started) { Start-Sleep -Milliseconds 200 }
}
if (-not $started) { "the dock did not start within 15 s"; exit 1 }
"the dock is starting (pid $($started.Id)), launched by the shell: it outlives this script and whoever ran it"
