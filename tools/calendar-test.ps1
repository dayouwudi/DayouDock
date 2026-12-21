# Test of the calendar on the published build. Its card must lie on our own desktop in a column of its own to the left
# of the clock and the to-do list, right above the desktop's window; the arrows turn the month and the today button
# comes back to it; a day clicked is the one ringed from then on (the month turns to it when it belongs to another).
# The calendar is of this computer's clock alone: nothing is read from anywhere. Runs the dock with a configuration
# of the test's own (see test-config.ps1).
param([string]$Exe = '', [switch]$Always)
$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [Text.Encoding]::UTF8
$root = (Resolve-Path "$PSScriptRoot\..").Path
if (-not $Exe) { $Exe = if (Test-Path "$root\dist\DayouDock.exe") { "$root\dist\DayouDock.exe" } else { "$root\src\DayouDock\bin\Release\net10.0-windows\win-x64\DayouDock.exe" } }
$out = "$PSScriptRoot\out"
[void][IO.Directory]::CreateDirectory($out)
Get-ChildItem $out -Filter 'e[0-9]-*.png' -ErrorAction SilentlyContinue | Remove-Item
. "$PSScriptRoot\test-config.ps1"
Assert-UserAway -Always:$Always

Add-Type -TypeDefinition @'
using System; using System.Runtime.InteropServices;
public static class CalendarTestNative {
    [StructLayout(LayoutKind.Sequential)] public struct RECT { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr FindWindowW(string cls, string title);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT rect);
    [DllImport("user32.dll")] public static extern bool SetProcessDpiAwarenessContext(IntPtr value);
}
'@
[void][CalendarTestNative]::SetProcessDpiAwarenessContext([IntPtr](-4))   # window sizes in real pixels, as the dock sees them

function Invoke-Dock { param([string[]]$DockArgs)
    $p = Start-Process -FilePath $Exe -ArgumentList $DockArgs -Wait -PassThru -WindowStyle Hidden
    if ($p.ExitCode -ne 0) { "   (diagnostics exit code $($p.ExitCode): see $(Join-Path $env:TEMP 'glassdock-diagnostics.log'))" }
}
function Log-Lines($pattern) { Select-String -Path $log -Encoding UTF8 -Pattern $pattern }
function Get-Rect([IntPtr]$h) { $r = New-Object CalendarTestNative+RECT; if ($h -eq [IntPtr]::Zero -or -not [CalendarTestNative]::GetWindowRect($h, [ref]$r)) { return $null }; return $r }
function Get-Card([string]$Name) { [CalendarTestNative]::FindWindowW('DayouDock.LayeredWindow', "DayouDock.$Name") }
function Describe-Card([string]$Name) {
    $r = Get-Rect (Get-Card $Name)
    if ($null -eq $r) { return 'no card' }
    return ('at {0},{1} {2}x{3}' -f ($r.Left + 35), ($r.Top + 35), ($r.Right - $r.Left - 70), ($r.Bottom - $r.Top - 70))
}
function Start-Dock([string]$json) {
    Get-Process DayouDock -ErrorAction SilentlyContinue | Stop-Process -Force
    Start-Sleep -Milliseconds 500
    $json | Set-Content -Encoding UTF8 $config
    Remove-Item $log -ErrorAction SilentlyContinue
    Start-Process -FilePath $Exe
    $sw = [Diagnostics.Stopwatch]::StartNew()
    while ($sw.ElapsedMilliseconds -lt 20000) {
        if ((Test-Path $log) -and (Select-String -Path $log -Pattern 'calendar: shown|ready in' -Quiet)) { break }
        Start-Sleep -Milliseconds 50
    }
    Start-Sleep -Milliseconds 1500
    if (Log-Lines 'config could not be read') { "   (the configuration the test wrote could not be read: the dock fell back on the one from before)" }
}
# What the calendar says it shows, as its parts: the month, the day chosen.
function Get-Calendar {
    Invoke-Dock @('--poke', 'clockpaint', 'wait:400')
    $line = (Log-Lines 'widget tick: ' | Select-Object -Last 1).Line
    if ($null -eq $line -or $line -notmatch 'calendar: (painted|waits) \| covered by: (.*?) \| now: (.*?) \| ticks: (\d+)') { return @{ Said = $line; Now = '' } }
    return @{ Did = $Matches[1]; Covered = $Matches[2]; Now = $Matches[3]; Line = $line }
}
# A click on the card, at window pixels (the card's own window has a margin of 35 px at the 125 % of this screen).
function Click-Card([int]$x, [int]$y) { [void](Invoke-Dock @('--poke', "kclick:$x,$y", 'wait:400')) }

$today = (Get-Date).Date
$month = $today.ToString('yyyy-MM')
# The month begins on the Monday of the week its first day is in; the cell clicked is the 21st of the six weeks (third row, Sunday).
$gridStart = $today.AddDays(1 - $today.Day).AddDays(-(([int]$today.DayOfWeek + 6) % 7))
$cell = $gridStart.AddDays(20)
$base = '{"Version":1,"Edge":"Bottom","ShowMode":"Always","IconSize":48,"Magnification":1.6,"ShowRunningApps":true,"FirstRunDone":true,"Pinned":[{"Target":"C:\\WINDOWS\\explorer.exe","Name":"Explorer"}]'

try {
    "1. the calendar $(Describe-Card 'calendar'); the clock $(Describe-Card 'clock'); the to-do list $(Describe-Card 'todo')   (expected, with the 125 % of this screen: the calendar at 1140,25 365x338, the others at 1530,25 and 1530,285)"
    [void](Invoke-Dock @('--snapshot', "$out\e1"))

    $order = @(& $Exe --poke zorder 2>$null | Where-Object { $_ -match '^[0-9A-F]{8}\s' })
    $calendarAt = -1; $deskAt = -1
    for ($i = 0; $i -lt $order.Count; $i++) {
        if ($order[$i] -match 'DayouDock\.LayeredWindow\s.*"DayouDock\.Calendar"') { $calendarAt = $i }
        if ($order[$i] -match 'DayouDock\.Desktop') { $deskAt = $i }
    }
    $between = @()
    # (Only with something in between is there a range to take: 30..29, of two next to each other, would not be empty.)
    if ($calendarAt -ge 0 -and $deskAt -gt $calendarAt + 1) { $between = @($order[($calendarAt + 1)..($deskAt - 1)] | Where-Object { $_ -notmatch '"DayouDock\.(clock|todo)"' }) }
    "2. the calendar is #$calendarAt in the order of windows, our desktop #$deskAt (the other cards may lie between); other windows between: $($between.Count)   (expected: nothing between)"

    Assert-UserStillAway "step 3"
    # --- turning the month, coming back, choosing a day
    $state = Get-Calendar
    "3. as it starts: $($state.Now)   (expected: $month shown, $($today.ToString('yyyy-MM-dd')) chosen)"
    Click-Card 362 62                                                     # forward
    $state = Get-Calendar
    "   after forward: $($state.Now)   (expected: $($today.AddMonths(1).ToString('yyyy-MM')) shown)"
    Click-Card 332 62                                                     # back
    Click-Card 332 62
    $state = Get-Calendar
    "   after forward, back, back: $($state.Now)   (expected: $($today.AddMonths(-1).ToString('yyyy-MM')) shown)"
    Click-Card 252 62                                                     # today (at the end of the head, before the arrows)
    $state = Get-Calendar
    "   after today: $($state.Now)   (expected: $month shown, $($today.ToString('yyyy-MM-dd')) chosen)"
    Click-Card 355 220                                                    # a day of the grid
    $state = Get-Calendar
    "   a day of the grid clicked (the Sunday of the third week): $($state.Now)   (expected: $($cell.ToString('yyyy-MM')) shown, $($cell.ToString('yyyy-MM-dd')) chosen)"
    [void](Invoke-Dock @('--snapshot', "$out\e2"))
    if ($cell -ne $today) {
        Click-Card 252 62                                                 # today again
        $state = Get-Calendar
        "   after today again: $($state.Now)   (expected: $month shown, $($today.ToString('yyyy-MM-dd')) chosen)"
    }

    Assert-UserStillAway "step 4"
    $process = Get-Process DayouDock | Select-Object -First 1
    $cpu = $process.TotalProcessorTime.TotalMilliseconds
    Start-Sleep -Seconds 10
    $process.Refresh()
    "4. idle over 10 s: cpu delta = $([int]($process.TotalProcessorTime.TotalMilliseconds - $cpu)) ms, private = $([int]($process.PrivateMemorySize64 / 1MB)) MB"

    "--- log (calendar lines) ---"
    Select-String -Path $log -Encoding UTF8 -Pattern 'calendar|WARN|ERROR' -ErrorAction SilentlyContinue | ForEach-Object { $_.Line.Substring(0, [Math]::Min(200, $_.Line.Length)) } | Select-Object -Last 20

    Start-Dock ($base + ',"Calendar":{"Enabled":false}}')
    "5. with the calendar switched off: $(Describe-Card 'calendar')   (expected: no card)"
}
finally {
    Restore-UserDock
}
