# Test of the configuration's safety net, on the published build. Every save keeps what the configuration was before,
# and a configuration that went missing or cannot be read is taken from that. Runs the dock with a configuration of
# the test's own (see test-config.ps1); the user's is never touched. The app sheet appears on screen for a few seconds,
# so the test runs by itself only once the user has been away for a few minutes.
param([string]$Exe = '', [switch]$Always)
$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [Text.Encoding]::UTF8
$root = (Resolve-Path "$PSScriptRoot\..").Path
if (-not $Exe) { $Exe = if (Test-Path "$root\dist\DayouDock.exe") { "$root\dist\DayouDock.exe" } else { "$root\src\DayouDock\bin\Release\net10.0-windows\win-x64\DayouDock.exe" } }
. "$PSScriptRoot\test-config.ps1"
Assert-UserAway -Always:$Always
$backupFile = Join-Path $testDir 'config.backup.json'

function Invoke-Dock { param([string[]]$DockArgs)
    $p = Start-Process -FilePath $Exe -ArgumentList $DockArgs -Wait -PassThru -WindowStyle Hidden
    if ($p.ExitCode -ne 0) { "   (diagnostics exit code $($p.ExitCode): see $(Join-Path $env:TEMP 'glassdock-diagnostics.log'))" }
}
function Stop-Dock { Get-Process DayouDock -ErrorAction SilentlyContinue | Stop-Process -Force; Start-Sleep -Milliseconds 600 }
function Start-Dock {
    Stop-Dock
    Remove-Item $log -ErrorAction SilentlyContinue
    $env:GLASSDOCK_TEST_HOLD = '1'   # the sheet must not close itself while the test drives it with messages
    Start-Process -FilePath $Exe
    Remove-Item Env:GLASSDOCK_TEST_HOLD
    $sw = [Diagnostics.Stopwatch]::StartNew()
    while ($sw.ElapsedMilliseconds -lt 20000) {
        if ((Test-Path $log) -and (Select-String -Path $log -Pattern 'ready in' -Quiet)) { break }
        Start-Sleep -Milliseconds 50
    }
    "   dock started: $($sw.ElapsedMilliseconds -lt 20000)"
    Start-Sleep -Milliseconds 2500
}
function Count-Pinned { param([string]$Path)
    if (-not (Test-Path $Path)) { return 'no file' }
    try { return @((Get-Content $Path -Raw | ConvertFrom-Json).Pinned).Count } catch { return 'not JSON' }
}
function Restored-From-Before { [bool](Select-String -Path $log -Encoding UTF8 -Pattern 'using what it was before it was last saved' -Quiet) }

try {
    # 1. One app kept. A change is saved, and what the configuration was before is kept beside it.
    '{"Version":1,"ShowMode":"Always","IconSize":64,"Magnification":1.6,"FirstRunDone":true,"Pinned":[{"Target":"C:\\WINDOWS\\explorer.exe","Name":"Explorer"}]}' | Set-Content -Encoding UTF8 $config
    Start-Dock
    "1. kept apps at the start: $(Count-Pinned $config)   (expected 1)"
    Invoke-Dock @('--poke', 'picker', 'wait:6000', 'pdown:150,175', 'pup:150,175', 'wait:800', 'prclick:20,20', 'wait:900')
    "   after a click in the sheet kept one more: $(Count-Pinned $config) kept, the file from before has $(Count-Pinned $backupFile)   (expected 2 and 1)"
    "   nothing was taken from a backup: $(-not (Restored-From-Before))   (expected True)"

    # 2. The configuration cannot be read any more (here: an empty file): what it was before comes back.
    Stop-Dock
    [IO.File]::WriteAllText($config, '')
    Start-Dock
    "2. with an empty configuration file: $(Count-Pinned $config) kept after the start, taken from before: $(Restored-From-Before)   (expected 1 and True)"
    "   the file itself is whole again: $(Count-Pinned $config), the one from before still has $(Count-Pinned $backupFile)   (expected 1 and 1)"

    # 3. A save after that: the file from before now holds what was just replaced (the whole configuration that was put
    #    back), never the empty one. One more app is kept for it, trying tiles until one is not kept already.
    $kept = Count-Pinned $config
    foreach ($tile in 2..6) {
        $x = [int](152.5 + $tile * 127.5)
        Invoke-Dock @('--poke', 'picker', 'wait:4000', "pdown:$x,175", "pup:$x,175", 'wait:800', 'prclick:20,20', 'wait:900')
        if ((Count-Pinned $config) -gt $kept) { break }
    }
    "3. after another change: $(Count-Pinned $config) kept, the file from before has $(Count-Pinned $backupFile)   (expected $($kept + 1) and $kept)"

    # 4. The configuration is gone altogether: same. What was kept is one change behind at the most.
    $keptAfter = Count-Pinned $config
    $keptBefore = Count-Pinned $backupFile
    Stop-Dock
    Remove-Item $config
    Start-Dock
    "4. with no configuration file: $(Count-Pinned $config) kept after the start, taken from before: $(Restored-From-Before)   (expected $keptBefore and True: the file from before had $keptBefore of the $keptAfter kept)"

    # 5. Neither file: a fresh configuration, as on a first run.
    Stop-Dock
    Remove-Item $config, $backupFile -ErrorAction SilentlyContinue
    Start-Dock
    "5. with neither file: taken from before: $(Restored-From-Before)   (expected False)"
}
finally {
    Restore-UserDock
}
