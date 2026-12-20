# Test of the world clock on the published build. Its card must lie at the top right of our own desktop, right above
# the desktop's window and below every other window; it shows the time of the zones chosen (this computer's own first,
# then a few common ones), two to a line, dimmed where it is night and marked where it is not the same day; a zone is
# added and taken out as the menu does; while a window covers the card nothing is painted; and it ticks once a minute.
# (That the card can be carried elsewhere is widget-drag-test.ps1.) A small window of the test's own is maximized over
# the card for a moment (closed again, that one process). Runs the dock with a configuration of the test's own; the
# user's is never touched (see test-config.ps1).
param([string]$Exe = '', [switch]$Always)
$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [Text.Encoding]::UTF8
$root = (Resolve-Path "$PSScriptRoot\..").Path
if (-not $Exe) { $Exe = if (Test-Path "$root\dist\DayouDock.exe") { "$root\dist\DayouDock.exe" } else { "$root\src\DayouDock\bin\Release\net10.0-windows\win-x64\DayouDock.exe" } }
$out = "$PSScriptRoot\out"
[void][IO.Directory]::CreateDirectory($out)
Get-ChildItem $out -Filter 'k[0-9]-*.png' -ErrorAction SilentlyContinue | Remove-Item
. "$PSScriptRoot\test-config.ps1"
Assert-UserAway -Always:$Always

Add-Type -TypeDefinition @'
using System; using System.Runtime.InteropServices;
public static class ClockTestNative {
    [StructLayout(LayoutKind.Sequential)] public struct RECT { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr FindWindowW(string cls, string title);
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] public static extern bool IsIconic(IntPtr h);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT rect);
    [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h, int cmd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetClassNameW(IntPtr h, System.Text.StringBuilder name, int max);
    [DllImport("user32.dll")] public static extern bool SetProcessDpiAwarenessContext(IntPtr value);
}
'@
[void][ClockTestNative]::SetProcessDpiAwarenessContext([IntPtr](-4))   # window sizes in real pixels, as the dock sees them

function Invoke-Dock { param([string[]]$DockArgs)
    $p = Start-Process -FilePath $Exe -ArgumentList $DockArgs -Wait -PassThru -WindowStyle Hidden
    if ($p.ExitCode -ne 0) { "   (diagnostics exit code $($p.ExitCode): see $(Join-Path $env:TEMP 'glassdock-diagnostics.log'))" }
}
function Log-Lines($pattern) { Select-String -Path $log -Encoding UTF8 -Pattern $pattern }
function Get-ClockWindow { [ClockTestNative]::FindWindowW('DayouDock.LayeredWindow', 'DayouDock.Clock') }
function Get-Rect([IntPtr]$h) { $r = New-Object ClockTestNative+RECT; if ($h -eq [IntPtr]::Zero -or -not [ClockTestNative]::GetWindowRect($h, [ref]$r)) { return $null }; return $r }
function Class-Of([IntPtr]$h) { $n = New-Object System.Text.StringBuilder 128; [void][ClockTestNative]::GetClassNameW($h, $n, 128); return $n.ToString() }
function Describe-Clock {
    $h = Get-ClockWindow
    $r = Get-Rect $h
    if ($null -eq $r) { return 'no window' }
    return ('#{0:X8} visible {1}, at {2},{3} {4}x{5}' -f [int64]$h, [ClockTestNative]::IsWindowVisible($h), $r.Left, $r.Top, ($r.Right - $r.Left), ($r.Bottom - $r.Top))
}
function Get-ClockHeight { $r = Get-Rect (Get-ClockWindow); if ($null -eq $r) { return 0 }; return $r.Bottom - $r.Top }
function Get-ClockWidth { $r = Get-Rect (Get-ClockWindow); if ($null -eq $r) { return 0 }; return $r.Right - $r.Left }
function Start-Dock([string]$json) {
    Get-Process DayouDock -ErrorAction SilentlyContinue | Stop-Process -Force
    Start-Sleep -Milliseconds 500
    $json | Set-Content -Encoding UTF8 $config
    Remove-Item $log -ErrorAction SilentlyContinue
    Start-Process -FilePath $Exe
    $sw = [Diagnostics.Stopwatch]::StartNew()
    while ($sw.ElapsedMilliseconds -lt 20000) {
        if ((Test-Path $log) -and (Select-String -Path $log -Pattern 'clock: shown|ready in' -Quiet)) { break }
        Start-Sleep -Milliseconds 50
    }
    Start-Sleep -Milliseconds 1500
    if (Log-Lines 'config could not be read') { "   (the configuration the test wrote could not be read: the dock fell back on the one from before)" }
}
# The last answer of the dock to a tick, as its parts: what it did, what covers it, what it shows, how many minutes passed.
function Get-Tick([string]$verb) {
    Invoke-Dock @('--poke', $verb, 'wait:300')
    $line = (Log-Lines 'widget tick: clock:' | Select-Object -Last 1).Line
    if ($null -eq $line) { return $null }
    if ($line -notmatch 'clock: (painted|waits) \| covered by: (.*?) \| (?:now: (.*?) \| )?ticks: (\d+)') { "   (as the dock said it: $($line.Substring([Math]::Max(0, $line.Length - 230))))"; return $null }
    return @{ Did = $Matches[1]; Covered = $Matches[2]; Now = $Matches[3]; Ticks = [int]$Matches[4]; Line = $line }
}
# What the card must show for these zones, worked out here from Windows' own time zones.
function Expected-Now([string[]]$Ids) {
    $now = [DateTimeOffset]::UtcNow
    $today = $now.ToLocalTime().Date
    $parts = foreach ($id in $Ids) {
        $there = [TimeZoneInfo]::ConvertTimeBySystemTimeZoneId($now, $id)
        $text = $labels[$id] + ' ' + $there.ToString('HH:mm')
        if ($there.Hour -ge 22 -or $there.Hour -lt 7) { $text += ' night' }
        $days = ($there.Date - $today).Days
        if ($days -lt 0) { $text += ' yesterday' } elseif ($days -gt 0) { $text += ' tomorrow' }
        $text
    }
    return ($parts -join ', ')
}

# The zones as the dock names them.
$zonesFile = "$out\zones.tsv"
$p = Start-Process -FilePath $Exe -ArgumentList @('--zones', $zonesFile) -Wait -PassThru -WindowStyle Hidden
$labels = @{}
$local = 'China Standard Time'
foreach ($line in Get-Content $zonesFile -Encoding UTF8) {
    $fields = $line -split "`t"
    if ($fields[0] -eq 'local') { $local = $fields[1] }
    elseif ($fields.Count -ge 2) { $labels[$fields[0]] = $fields[1] }
}
$defaults = @($local) + @('Romance Standard Time', 'Eastern Standard Time', 'Pacific Standard Time' | Where-Object { $_ -ne $local })
"zones Windows knows: $($labels.Count); shown before any is chosen: $($defaults -join ', ')"

$base = '{"Version":1,"Edge":"Bottom","ShowMode":"Always","IconSize":48,"Magnification":1.6,"ShowRunningApps":true,"FirstRunDone":true,"Pinned":[{"Target":"C:\\WINDOWS\\explorer.exe","Name":"Explorer"}]'
$app = $null
try {
    Start-Dock ($base + '}')
    "1. the card: $(Describe-Clock)   (expected: visible; with the 125 % of this screen its window is 435 wide, at x 1495 and y -10: the card itself 25 px from the top and 25 px from the right edge of the screen)"
    $r = Get-Rect (Get-ClockWindow)
    if ($r) { "   the card on screen: $($r.Left + 35),$($r.Top + 35) $($r.Right - $r.Left - 70)x$($r.Bottom - $r.Top - 70), its right edge at $($r.Right - 35)   (expected: 1530,25; 365x235; right edge 1895)" }

    # Above our desktop, below everything that shows.
    $order = @(& $Exe --poke zorder 2>$null | Where-Object { $_ -match '^[0-9A-F]{8}\s' })
    $clockAt = -1; $deskAt = -1
    for ($i = 0; $i -lt $order.Count; $i++) {
        if ($order[$i] -match 'DayouDock\.LayeredWindow\s.*"DayouDock\.Clock"') { $clockAt = $i }
        if ($order[$i] -match 'DayouDock\.Desktop') { $deskAt = $i }
    }
    $between = @(); $showing = @()
    if ($clockAt -ge 0 -and $deskAt -gt $clockAt) {
        # The to-do list's card lies on the desktop too: it may be between. Anything else that shows must not be.
        $between = @($order[($clockAt + 1)..($deskAt - 1)] | Where-Object { $_ -notmatch '"DayouDock.(clock|todo|calendar)"' })
        foreach ($line in $between) {
            $h = [IntPtr][Convert]::ToInt64($line.Substring(0, 8), 16)
            if (-not [ClockTestNative]::IsIconic($h)) { $showing += $line }
        }
    }
    "2. the card is #$clockAt in the order of windows, our desktop #$deskAt (the to-do list's card may lie between); other windows between: $($between.Count), of which $(@($showing).Count) show   (expected: nothing showing between)"

    # What it shows.
    Invoke-Dock @('--snapshot', "$out\k1")
    $tick = Get-Tick 'clockpaint'
    $expected = Expected-Now $defaults
    if ($tick -and $tick.Now -ne $expected) { Start-Sleep -Milliseconds 1500; $tick = Get-Tick 'clockpaint'; $expected = Expected-Now $defaults }   # the minute may have changed in between
    "3. the card shows: $($tick.Now)   (covered here by: $($tick.Covered))"
    "   as it must be: $expected"
    "   the same: $($tick.Now -eq $expected)   (expected True)"
    "-> k1-clock-composite.png"

    Assert-UserStillAway "step 4"
    # A zone in and out, the way the menu does it.
    $before = Get-ClockWidth
    Invoke-Dock @('--poke', '"zone:Tokyo Standard Time"', 'wait:400')
    $added = Get-ClockWidth
    $saved = (Get-Content $config -Raw | ConvertFrom-Json).WorldClock
    "4. after adding a zone (the fifth: a third column): the card grew by $($added - $before) px in width; saved: $($saved.Zones.Count) zones, chosen: $($saved.ZonesChosen)   (expected: 170; 5 and True)"
    $tick = Get-Tick 'clockpaint'
    $withTokyo = @($local) + @('Romance Standard Time', 'Eastern Standard Time', 'Pacific Standard Time' | Where-Object { $_ -ne $local }) + @('Tokyo Standard Time')
    $expected = Expected-Now $withTokyo
    if ($tick -and $tick.Now -ne $expected) { Start-Sleep -Milliseconds 1500; $tick = Get-Tick 'clockpaint'; $expected = Expected-Now $withTokyo }
    "   it shows: $($tick.Now)"
    "   as it must be: $expected"
    "   the same: $($tick.Now -eq $expected)   (expected True)"
    Invoke-Dock @('--poke', '"zone:Tokyo Standard Time"', 'wait:400')
    $removed = Get-ClockWidth
    "   after taking it out again: the card is back to $removed px wide, $((Get-Content $config -Raw | ConvertFrom-Json).WorldClock.Zones.Count) zones   (expected: $before and 4)"

    Assert-UserStillAway "step 5"
    # A window over the card: nothing is painted until it is gone.
    $start = New-Object System.Diagnostics.ProcessStartInfo
    $start.FileName = Join-Path $env:WINDIR 'System32\charmap.exe'
    $start.UseShellExecute = $false
    $app = [System.Diagnostics.Process]::Start($start)
    foreach ($i in 1..40) { Start-Sleep -Milliseconds 250; $app.Refresh(); if ($app.MainWindowHandle -ne [IntPtr]::Zero) { break } }
    $class = Class-Of $app.MainWindowHandle
    [void][ClockTestNative]::ShowWindow($app.MainWindowHandle, 3)   # maximized: over the card
    Start-Sleep -Milliseconds 1500
    $tick = Get-Tick 'clocktick'
    "5. with the test's window maximized over the card: $($tick.Did), covered by: $($tick.Covered)   (expected: waits, covered by a window of class $class)"
    "   the test's window is among them: $($tick.Covered -like "*$class*")   (expected True)"
    [void][ClockTestNative]::ShowWindow($app.MainWindowHandle, 6)   # minimized: the card is uncovered again
    Start-Sleep -Milliseconds 1500
    $tick = Get-Tick 'clocktick'
    "   after it was minimized: $($tick.Did), covered by: $($tick.Covered)   (expected: painted with nothing, or waits with only what the lock screen puts there; never the test's window)"
    "   the test's window is among them: $($tick.Covered -like "*$class*")   (expected False)"
    [void]$app.CloseMainWindow(); Start-Sleep -Milliseconds 700
    if (-not $app.HasExited) { $app.Kill() }
    $app = $null

    Assert-UserStillAway "step 6"
    # Once a minute, at the minute.
    $first = Get-Tick 'clocktick'
    Start-Sleep -Seconds (63 - (Get-Date).Second)
    $second = Get-Tick 'clocktick'
    "6. minutes since the card was shown: $($first.Ticks), then $($second.Ticks) after the next minute began   (expected: one more)"

    Assert-UserStillAway "step 7"
    # What it costs while idle.
    $process = Get-Process DayouDock | Select-Object -First 1
    $cpu = $process.TotalProcessorTime.TotalMilliseconds
    Start-Sleep -Seconds 10
    $process.Refresh()
    "7. idle over 10 s: cpu delta = $([int]($process.TotalProcessorTime.TotalMilliseconds - $cpu)) ms, private = $([int]($process.PrivateMemorySize64 / 1MB)) MB"
    Copy-Item $log "$out\clock-test-log.txt" -Force   # the log of this dock before the next start writes over it

    # Our own desktop switched off: no card to lie on.
    Start-Dock ($base.Substring(0, $base.Length - 1) + '],"Desktop":{"Enabled":false}}')
    "8. with our own desktop switched off: $(Describe-Clock)   (expected: no window)"

    "--- log (clock lines, the dock with our desktop on) ---"
    Select-String -Path "$out\clock-test-log.txt" -Encoding UTF8 -Pattern 'clock|widget tick|world clock|WARN|ERROR' | ForEach-Object { $_.Line.Substring(0, [Math]::Min(200, $_.Line.Length)) } | Select-Object -Last 24
}
finally {
    if ($app -and -not $app.HasExited) { $app.Kill() }
    Restore-UserDock
}
