# Test of the to-do list on the published build. Its card must lie at the top right of our own desktop, right above
# the desktop's window; a click on its line opens the box to type in (the plain Windows edit control); what is typed
# and entered becomes an item, saved in the file at once; a click on a circle marks an item done and undone; the cross
# at the end of a line takes it out; the list is still there after a restart; and what was done yesterday is gone the
# next day. Drives the card and the box with messages only. Runs the dock with a configuration and a list of the test's
# own; the user's are never touched (see test-config.ps1).
param([string]$Exe = '', [switch]$Always)
$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [Text.Encoding]::UTF8
$root = (Resolve-Path "$PSScriptRoot\..").Path
if (-not $Exe) { $Exe = if (Test-Path "$root\dist\DayouDock.exe") { "$root\dist\DayouDock.exe" } else { "$root\src\DayouDock\bin\Release\net10.0-windows\win-x64\DayouDock.exe" } }
$out = "$PSScriptRoot\out"
[void][IO.Directory]::CreateDirectory($out)
Get-ChildItem $out -Filter 't[0-9]-*.png' -ErrorAction SilentlyContinue | Remove-Item
. "$PSScriptRoot\test-config.ps1"
Assert-UserAway -Always:$Always
$todos = Join-Path $testDir 'todos.json'

Add-Type -TypeDefinition @'
using System; using System.Runtime.InteropServices;
public static class TodoTestNative {
    [StructLayout(LayoutKind.Sequential)] public struct RECT { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr FindWindowW(string cls, string title);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr FindWindowExW(IntPtr parent, IntPtr after, string cls, string title);
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] public static extern bool IsIconic(IntPtr h);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT rect);
    [DllImport("user32.dll")] public static extern bool PostMessageW(IntPtr h, uint msg, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] public static extern bool SetProcessDpiAwarenessContext(IntPtr value);
}
'@
[void][TodoTestNative]::SetProcessDpiAwarenessContext([IntPtr](-4))   # window sizes in real pixels, as the dock sees them

function Invoke-Dock { param([string[]]$DockArgs)
    $p = Start-Process -FilePath $Exe -ArgumentList $DockArgs -Wait -PassThru -WindowStyle Hidden
    if ($p.ExitCode -ne 0) { "   (diagnostics exit code $($p.ExitCode): see $(Join-Path $env:TEMP 'glassdock-diagnostics.log'))" }
}
function Log-Lines($pattern) { Select-String -Path $log -Encoding UTF8 -Pattern $pattern }
function Get-Rect([IntPtr]$h) { $r = New-Object TodoTestNative+RECT; if ($h -eq [IntPtr]::Zero -or -not [TodoTestNative]::GetWindowRect($h, [ref]$r)) { return $null }; return $r }
function Describe-Window([IntPtr]$h) {
    $r = Get-Rect $h
    if ($null -eq $r) { return 'no window' }
    return ('#{0:X8} visible {1}, at {2},{3} {4}x{5}' -f [int64]$h, [TodoTestNative]::IsWindowVisible($h), $r.Left, $r.Top, ($r.Right - $r.Left), ($r.Bottom - $r.Top))
}
function Get-Card { [TodoTestNative]::FindWindowW('DayouDock.LayeredWindow', 'DayouDock.Todo') }
function Get-Box { [TodoTestNative]::FindWindowW('DayouDock.Edit', 'DayouDock.Edit') }
function Get-CardHeight { $r = Get-Rect (Get-Card); if ($null -eq $r) { return 0 }; return $r.Bottom - $r.Top }
function Get-Saved { if (-not (Test-Path $todos)) { return $null }; return (Get-Content $todos -Raw -Encoding UTF8 | ConvertFrom-Json).Items }
function Start-Dock([string]$json) {
    Get-Process DayouDock -ErrorAction SilentlyContinue | Stop-Process -Force
    Start-Sleep -Milliseconds 500
    $json | Set-Content -Encoding UTF8 $config
    Remove-Item $log -ErrorAction SilentlyContinue
    Start-Process -FilePath $Exe
    $sw = [Diagnostics.Stopwatch]::StartNew()
    while ($sw.ElapsedMilliseconds -lt 20000) {
        if ((Test-Path $log) -and (Select-String -Path $log -Pattern 'todo: shown|ready in' -Quiet)) { break }
        Start-Sleep -Milliseconds 50
    }
    Start-Sleep -Milliseconds 1500
    if (Log-Lines 'config could not be read') { "   (the configuration the test wrote could not be read: the dock fell back on the one from before)" }
}
# Where things are on the card in window pixels, with the 125 % of this screen: the card is 365 wide; its line for
# new items is 48 high, 50 below the card's top; a row is 42.5 high; the circles 34 from the card's left, the crosses
# 10 from the edge the cross begins at (which is 42.5 from the card's right).
$cardLeft = 35; $firstRow = 169; $rowStep = 43; $circleX = $cardLeft + 34; $crossX = 367

try {
    Remove-Item $todos, "$todos.broken.json", "$todos.tmp" -ErrorAction SilentlyContinue
    $base = '{"Version":1,"Edge":"Bottom","ShowMode":"Always","IconSize":48,"Magnification":1.6,"ShowRunningApps":true,"FirstRunDone":true,"WorldClock":{"Enabled":false},"Pinned":[{"Target":"C:\\WINDOWS\\explorer.exe","Name":"Explorer"}]'
    Start-Dock ($base + '}')
    "1. the empty card: $(Describe-Window (Get-Card))   (expected: visible; its window 435 wide and 188 high, at x 1495 and y -10: the card itself at 1530,25, 25 px from the top and the right edge of the screen, with its title and the line to type in only)"
    $order = @(& $Exe --poke zorder 2>$null | Where-Object { $_ -match '^[0-9A-F]{8}\s' })
    $cardAt = -1; $deskAt = -1
    for ($i = 0; $i -lt $order.Count; $i++) {
        if ($order[$i] -match 'DayouDock\.LayeredWindow\s.*"DayouDock\.Todo"') { $cardAt = $i }
        if ($order[$i] -match 'DayouDock\.Desktop') { $deskAt = $i }
    }
    "2. the card is #$cardAt in the order of windows, our desktop #$deskAt   (expected: the card before our desktop, the calendar's card may lie between)"

    Assert-UserStillAway "step 3"
    # 3. Two to-dos, typed into the box as the keyboard would.
    Invoke-Dock @('--poke', 'todoedit', 'wait:700')
    $box = Get-Box
    $edit = [TodoTestNative]::FindWindowExW($box, [IntPtr]::Zero, 'Edit', $null)
    "3. the box to type in: $(Describe-Window $box); its edit control: $('{0:X8}' -f [int64]$edit)   (expected: visible at 1553,75 320x48, right over the card's line, with an edit control in it)"
    Invoke-Dock @('--poke', '"todo:Buy milk"', 'wait:500', '"todo:Reply to the mail"', 'wait:500')
    $saved = @(Get-Saved)
    "   typed two: $($saved.Count) saved: $($saved | ForEach-Object { $_.Text })   (expected: 2: Buy milk, Reply to the mail)"
    "   the card grew to $(Get-CardHeight) px high; the box is still open: $([TodoTestNative]::IsWindowVisible($box))   (expected: 288 and True)"
    "   the box again: $(Describe-Window $box)   (expected: still at 1553,75 320x48, over the line, which did not move)"
    $order = @(& $Exe --poke zorder 2>$null | Where-Object { $_ -match '^[0-9A-F]{8}\s' })
    $boxAt = [Array]::IndexOf($order, @($order | Where-Object { $_ -match 'DayouDock\.Edit' })[0])
    $cardAt = [Array]::IndexOf($order, @($order | Where-Object { $_ -match '"DayouDock\.Todo"' })[0])
    "   the box is #$boxAt in the order of windows, the card #$cardAt   (expected: the box right before its card, both under the other windows)"

    Assert-UserStillAway "step 4"
    # 4. A click on the circle of the first row: done (it moves under the open ones). A click there: to do again.
    Invoke-Dock @('--poke', "tmove:$circleX,$firstRow", "tclick:$circleX,$firstRow", 'wait:500')
    $saved = @(Get-Saved)
    $first = $saved | Where-Object { $_.Text -eq 'Reply to the mail' }
    "4. after a click on the circle of '$($first.Text)': done = $($first.Done), when = $($first.DoneAt)   (expected: True and a time)"
    "   as the dock said: $((Log-Lines 'to-do list:' | Select-Object -Last 1).Line -replace '^.*\] ', '')"
    $doneRow = $firstRow + $rowStep
    Invoke-Dock @('--poke', "tmove:$circleX,$doneRow", "tclick:$circleX,$doneRow", 'wait:500')
    $first = @(Get-Saved) | Where-Object { $_.Text -eq 'Reply to the mail' }
    "   after a click on it in its place under the open ones: done = $($first.Done), when = $($first.DoneAt)   (expected: False and nothing)"
    [void](Invoke-Dock @('--snapshot', "$out\t1"))
    Copy-Item $log "$out\todo-test-log.txt" -Force   # the log of the first dock: the next start writes over the file

    Assert-UserStillAway "step 5"
    # 5. The cross at the end of a line (it shows when the pointer is on the line): the item goes.
    $second = $firstRow + $rowStep
    Invoke-Dock @('--poke', "tmove:$circleX,$second", 'wait:200', "tmove:$crossX,$second", "tclick:$crossX,$second", 'wait:500')
    $saved = @(Get-Saved)
    "5. after a click on the cross of the second line: $($saved.Count) left: $(($saved | ForEach-Object { $_.Text }) -join ', ')   (expected: 1: Reply to the mail)"
    [void](Invoke-Dock @('--snapshot', "$out\t2"))

    Assert-UserStillAway "step 6"
    # 6. Escape closes the box; the list is still there after a restart; what was done yesterday is cleared.
    [void][TodoTestNative]::PostMessageW($edit, 0x0100, [IntPtr]0x1B, [IntPtr]::Zero)
    Start-Sleep -Milliseconds 600
    "6. the box after Escape: $(Describe-Window (Get-Box))   (expected: not visible)"
    $yesterday = (Get-Date).Date.AddDays(-1).ToString('yyyy-MM-dd') + 'T18:00:00' + ((Get-Date).ToString('zzz'))
    $today = (Get-Date).Date.AddHours(9).ToString('yyyy-MM-dd') + 'T09:00:00' + ((Get-Date).ToString('zzz'))
    # Each item in parentheses: without them the commas make one array of the whole, and the + joins it with spaces.
    $items = @(
        ('{"Id":"a6b4c2d1-0000-4000-8000-000000000001","Text":"Kept from yesterday, still to do","Done":false,"Created":"' + $yesterday + '","DoneAt":null}'),
        ('{"Id":"a6b4c2d1-0000-4000-8000-000000000002","Text":"Done yesterday","Done":true,"Created":"' + $yesterday + '","DoneAt":"' + $yesterday + '"}'),
        ('{"Id":"a6b4c2d1-0000-4000-8000-000000000003","Text":"Done today","Done":true,"Created":"' + $today + '","DoneAt":"' + $today + '"}')
    )
    ('{"Version":1,"Items":[' + ($items -join ',') + ']}') | Set-Content -Encoding UTF8 $todos
    Start-Dock ($base + '}')
    $saved = @(Get-Saved)
    "   after a restart with a list of three (one done yesterday): the card $(Describe-Window (Get-Card))"
    "   saved now: $($saved.Count): $(($saved | ForEach-Object { $_.Text }) -join ', ')   (expected: 2: the one done yesterday was cleared; the card 288 px high)"
    [void](Invoke-Dock @('--snapshot', "$out\t3"))

    Assert-UserStillAway "step 7"
    # 7. What it costs while idle.
    $process = Get-Process DayouDock | Select-Object -First 1
    $cpu = $process.TotalProcessorTime.TotalMilliseconds
    Start-Sleep -Seconds 10
    $process.Refresh()
    "7. idle over 10 s: cpu delta = $([int]($process.TotalProcessorTime.TotalMilliseconds - $cpu)) ms, private = $([int]($process.PrivateMemorySize64 / 1MB)) MB"
    Copy-Item $log "$out\todo-test-log-2.txt" -Force   # the log of this dock before the next start writes over it

    # Switched off: no card.
    Start-Dock ($base + ',"Todo":{"Enabled":false}}')
    "8. with the to-do list switched off: $(Describe-Window (Get-Card))   (expected: no window)"

    "--- log (to-do lines) ---"
    Select-String -Path "$out\todo-test-log.txt" -Encoding UTF8 -Pattern 'todo|to-do|WARN|ERROR' -ErrorAction SilentlyContinue | ForEach-Object { $_.Line.Substring(0, [Math]::Min(200, $_.Line.Length)) } | Select-Object -Last 20
}
finally {
    Restore-UserDock
}
