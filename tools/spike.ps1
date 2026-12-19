# Runs the phase-0 spike in a given glass mode, captures it mid-animation and at rest, prints its log.
param(
    [string]$Mode = "wall",
    [int]$Seconds = 4,
    [int]$Hold = 8,
    [string]$Pose = "magnify",
    [int]$X = 300, [int]$Y = 700, [int]$W = 1320, [int]$H = 340
)
$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [Text.Encoding]::UTF8
$exe = (Resolve-Path "$PSScriptRoot\..\src\DayouDock\bin\Release\net10.0-windows\win-x64\DayouDock.exe").Path
$log = "$PSScriptRoot\out\spike-$Mode.log"
$out = "$PSScriptRoot\out"
[void][System.IO.Directory]::CreateDirectory($out)
if (Test-Path $log) { Remove-Item $log }

Start-Process -FilePath $exe -ArgumentList "--spike", "--mode", $Mode, "--seconds", $Seconds, "--hold", $Hold, "--pose", $Pose, "--log", $log
$first = 1800
Start-Sleep -Milliseconds $first
& "$PSScriptRoot\shot.ps1" -X $X -Y $Y -W $W -H $H -Out "$out\spike-$Mode-anim.png" -DelayMs 0 | Out-Null
$wait = [int](($Seconds + 1.2) * 1000) - $first
if ($wait -gt 0) { Start-Sleep -Milliseconds $wait }
& "$PSScriptRoot\shot.ps1" -X $X -Y $Y -W $W -H $H -Out "$out\spike-$Mode-pose.png" -DelayMs 0 | Out-Null
Wait-Process -Name DayouDock -Timeout 90 -ErrorAction SilentlyContinue
"--- log ---"
Get-Content $log
