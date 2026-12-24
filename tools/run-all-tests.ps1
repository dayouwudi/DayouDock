# Runs the tests in turn on the published build and collects what each had to say. Each test takes over the dock for
# its duration and puts the user's dock back when it ends; this one puts it back once more at the very end, whatever
# came of the tests. Nothing runs while the user is at the machine (see test-config.ps1); -Always runs regardless.
#   -Only headless-test,more-test   runs just those.   Each test's full output lands in tools\out\<name>.txt.
param([switch]$Always, [string[]]$Only = @())
$ErrorActionPreference = 'Continue'
[Console]::OutputEncoding = [Text.Encoding]::UTF8
$root = (Resolve-Path "$PSScriptRoot\..").Path
$out = "$PSScriptRoot\out"
[void][IO.Directory]::CreateDirectory($out)
$exe = if (Test-Path "$root\dist\DayouDock.exe") { "$root\dist\DayouDock.exe" } else { "$root\src\DayouDock\bin\Release\net10.0-windows\win-x64\DayouDock.exe" }
. "$PSScriptRoot\test-config.ps1"
$userDock = $env:GLASSDOCK_USER_DOCK_EXE
$running = Get-Process DayouDock -ErrorAction SilentlyContinue | Select-Object -First 1
if ($running) { $userDock = $running.Path }
$env:GLASSDOCK_USER_DOCK_EXE = $userDock
"idle for $([int]((Get-IdleMs) / 1000)) s; the user's dock to put back: $userDock"
# The test of dragging the cards comes last: it injects real pointer input, which makes the next idle check believe the user came back.
$tests = 'config-selftest', 'headless-test', 'edge-test', 'more-test', 'switch-test', 'tie-test', 'hidden-test', 'picker-test', 'files-test', 'config-backup-test', 'crowd-test', 'clock-test', 'calendar-test', 'measure-idle', 'desktop-test', 'widget-drag-test'
# With "-File" a list comes as one word: "a,b" is two names.
$Only = @($Only | ForEach-Object { $_ -split ',' } | Where-Object { $_ })
if ($Only.Count -gt 0) { $tests = @($tests | Where-Object { $Only -contains $_ }) }
$failed = @()
try {
    $global:LASTEXITCODE = 0
    foreach ($test in $tests) {
        "=================== $test ==================="
        if ($test -eq 'config-selftest') {
            $folder = "$out\selftest"
            Remove-Item $folder -Recurse -Force -ErrorAction SilentlyContinue
            $p = Start-Process -FilePath $exe -ArgumentList @('--config-selftest', $folder) -Wait -PassThru -WindowStyle Hidden
            Get-Content "$folder\selftest.txt" -ErrorAction SilentlyContinue
            if ($p.ExitCode -ne 0) { $failed += $test }
            continue
        }
        $idle = [int](& "$PSScriptRoot\idle.ps1")
        if (-not $Always -and $idle -lt 3 * 60000) { "stopped: the user was at the machine $([int]($idle / 1000)) s ago"; break }
        $sw = [Diagnostics.Stopwatch]::StartNew()
        $testArgs = @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', "$PSScriptRoot\$test.ps1")   # a switch goes on its own, never as "-Always:False"
        if ($Always) { $testArgs += '-Always' }
        $utf8 = New-Object Text.UTF8Encoding $false
        $file = "$out\$test.txt"
        [IO.File]::WriteAllText($file, "", $utf8)
        & powershell @testArgs 2>&1 | ForEach-Object {
            $line = "$_"
            [IO.File]::AppendAllText($file, $line + [Environment]::NewLine, $utf8)
            if ($line -notmatch '^\d\d:\d\d:\d\d' -and $line -notmatch '^\s*$') { $line.Substring(0, [Math]::Min(230, $line.Length)) }
        }
        "   ($test took $([int]$sw.Elapsed.TotalSeconds) s)"
        if ($LASTEXITCODE -ne 0) { $failed += $test; "   $test ended with an error" }
    }
}
finally {
    Remove-Item Env:GLASSDOCK_TEST_CONFIG_DIR, Env:GLASSDOCK_TEST_HOLD -ErrorAction SilentlyContinue
    # Through the running shell, so that the user's dock is in no job of whoever ran the tests (see test-config.ps1).
    if (-not (Get-Process DayouDock -ErrorAction SilentlyContinue) -and $userDock -and (Test-Path $userDock)) {
        Start-Process -FilePath explorer.exe -ArgumentList ('"' + $userDock + '"') -WindowStyle Hidden
        "the user's dock is running again"
    }
}
"=================== failed: $($failed.Count) ================"
