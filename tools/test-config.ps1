# Dot-source this from a test:  . "$PSScriptRoot\test-config.ps1"
# Gives the test a folder of its own under tools\out and makes the dock it starts read and write its configuration and
# its log there: DayouDock looks in $env:GLASSDOCK_TEST_CONFIG_DIR when it is set. The user's own configuration is
# never read, replaced or restored by a test, so nothing a test does can cost the user what they set up.
$toolsDir = $PSScriptRoot
$testDir = "$toolsDir\out\testdata"
[void][IO.Directory]::CreateDirectory($testDir)
$config = Join-Path $testDir 'config.json'
$log = Join-Path $testDir 'log.txt'
$env:GLASSDOCK_TEST_CONFIG_DIR = $testDir
foreach ($stale in 'config.json', 'config.json.tmp', 'config.backup.json', 'config.backup.json.tmp', 'log.txt') {
    Remove-Item (Join-Path $testDir $stale) -ErrorAction SilentlyContinue
}

# Every test takes over the dock: it ends the one that is running and shows its own, sheets and small windows included.
# So a test runs on its own only once the user has been away from mouse and keyboard for a few minutes; -Always runs
# it regardless. Call it right after the param block:  Assert-UserAway -Always:$Always
function Get-IdleMs { [int](& "$toolsDir\idle.ps1") }
function Assert-UserAway {
    param([int]$Minutes = 3, [switch]$Always)
    $idle = Get-IdleMs
    if ($Always -or $idle -ge $Minutes * 60000) { return }
    "skipped: the user was at the machine $([int]($idle / 1000)) s ago. This test takes over the dock, so it runs by itself once the user has been away for $Minutes minutes; -Always runs it regardless."
    exit 0
}

# The user's dock. Which program it ran is remembered here (or taken from GLASSDOCK_USER_DOCK_EXE when a batch ended it
# before the tests began), and Restore-UserDock starts it again as the user's own: without anything a test set for its
# dock, and through the running shell so that it is in no job of whoever runs the test. An AI assistant's shell keeps its
# commands in a job that is ended when the assistant goes away, and the user's dock must not go away with it
# (2026-12-21: it did). It belongs in the finally block of every test, so that the user finds their dock running
# whatever came of it.
$script:userDockExe = $env:GLASSDOCK_USER_DOCK_EXE
$running = Get-Process DayouDock -ErrorAction SilentlyContinue | Select-Object -First 1
if ($running) { $script:userDockExe = $running.Path }
$script:idleAtStart = Get-IdleMs
$script:startedTick = [Environment]::TickCount

function Restore-UserDock {
    Get-Process DayouDock -ErrorAction SilentlyContinue | Stop-Process -Force
    if (-not $script:userDockExe -or -not (Test-Path $script:userDockExe)) { return }
    $kept = @{ GLASSDOCK_TEST_CONFIG_DIR = $env:GLASSDOCK_TEST_CONFIG_DIR; GLASSDOCK_TEST_HOLD = $env:GLASSDOCK_TEST_HOLD }
    Remove-Item Env:GLASSDOCK_TEST_CONFIG_DIR, Env:GLASSDOCK_TEST_HOLD -ErrorAction SilentlyContinue
    try { Start-Process -FilePath explorer.exe -ArgumentList ('"' + $script:userDockExe + '"') -WindowStyle Hidden }
    finally {
        $env:GLASSDOCK_TEST_CONFIG_DIR = $kept.GLASSDOCK_TEST_CONFIG_DIR
        if ($kept.GLASSDOCK_TEST_HOLD) { $env:GLASSDOCK_TEST_HOLD = $kept.GLASSDOCK_TEST_HOLD }
    }
    "the user's dock is running again"
}

# The user came back while the test was running: thrown so that the test stops at once (its finally block then puts
# the user's dock back). Untouched, the time since the last input only grows, so anything less means input arrived.
function Assert-UserStillAway {
    param([string]$Step = '')
    $expected = $script:idleAtStart + ([Environment]::TickCount - $script:startedTick)
    if ((Get-IdleMs) + 2000 -lt $expected) { throw "the user came back$($(if ($Step) { " ($Step)" })): the test stops here" }
}
