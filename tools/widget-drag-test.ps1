# Test of carrying the cards on our own desktop, on the published build, with the real pointer (input is injected, as a
# mouse would send it): over a card's title the pointer is the four-way "move" one, over the line to type in it is not;
# pressed on a title and moved, the card follows and stays where it is let go; where it was put is in the configuration
# and the card is there again after a restart; the to-do list, moved by nobody, goes up to the top of the screen; carried
# past the edge of the screen the card stays on it whole; a press on the line to type in that moves carries the list and
# does not open the box, a click there does; and "back to the default place" puts a card at the top right again.
# It moves the real pointer, so it runs only once the user has been away for a few minutes; the cards lie under every
# other window, so when a window covers them the test minimizes the windows (the desktop is toggled, as Win+D does)
# and brings them back at the end; and once it has begun it can no longer tell that the user came back (its own input
# reads as theirs), so it is short. Runs the dock with a configuration and a list of the test's own; the user's are
# never touched (see test-config.ps1).
param([string]$Exe = '', [switch]$Always)
$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [Text.Encoding]::UTF8
$root = (Resolve-Path "$PSScriptRoot\..").Path
if (-not $Exe) { $Exe = if (Test-Path "$root\dist\DayouDock.exe") { "$root\dist\DayouDock.exe" } else { "$root\src\DayouDock\bin\Release\net10.0-windows\win-x64\DayouDock.exe" } }
$out = "$PSScriptRoot\out"
[void][IO.Directory]::CreateDirectory($out)
Get-ChildItem $out -Filter 'g[0-9]-*.png' -ErrorAction SilentlyContinue | Remove-Item
. "$PSScriptRoot\test-config.ps1"
Assert-UserAway -Always:$Always
$todos = Join-Path $testDir 'todos.json'

Add-Type -TypeDefinition @'
using System; using System.Runtime.InteropServices;
public static class DragNative {
    [StructLayout(LayoutKind.Sequential)] public struct RECT { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] public struct POINT { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] public struct CURSORINFO { public int cbSize, flags; public IntPtr hCursor; public POINT pt; }
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr FindWindowW(string cls, string title);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr FindWindowExW(IntPtr parent, IntPtr after, string cls, string title);
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT rect);
    [DllImport("user32.dll")] public static extern bool PostMessageW(IntPtr h, uint msg, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] public static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] public static extern bool GetCursorPos(out POINT p);
    [DllImport("user32.dll")] public static extern bool GetCursorInfo(ref CURSORINFO info);
    [DllImport("user32.dll")] public static extern IntPtr LoadCursorW(IntPtr instance, IntPtr name);
    [DllImport("user32.dll")] public static extern void mouse_event(uint flags, int dx, int dy, uint data, UIntPtr extra);
    [DllImport("user32.dll")] public static extern bool SetProcessDpiAwarenessContext(IntPtr value);
    [DllImport("user32.dll")] public static extern IntPtr WindowFromPoint(POINT p);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetClassNameW(IntPtr h, System.Text.StringBuilder name, int max);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetWindowTextW(IntPtr h, System.Text.StringBuilder text, int max);
}
'@
[void][DragNative]::SetProcessDpiAwarenessContext([IntPtr](-4))   # screen coordinates in real pixels, as the dock sees them

function Invoke-Dock { param([string[]]$DockArgs)
    $p = Start-Process -FilePath $Exe -ArgumentList $DockArgs -Wait -PassThru -WindowStyle Hidden
    if ($p.ExitCode -ne 0) { "   (diagnostics exit code $($p.ExitCode): see $(Join-Path $env:TEMP 'glassdock-diagnostics.log'))" }
}
function Log-Lines($pattern) { Select-String -Path $log -Encoding UTF8 -Pattern $pattern }
function Get-Rect([IntPtr]$h) { $r = New-Object DragNative+RECT; if ($h -eq [IntPtr]::Zero -or -not [DragNative]::GetWindowRect($h, [ref]$r)) { return $null }; return $r }
function Get-Card([string]$Name) { [DragNative]::FindWindowW('DayouDock.LayeredWindow', "DayouDock.$Name") }
function Get-Box { [DragNative]::FindWindowW('DayouDock.Edit', 'DayouDock.Edit') }
# Where the card itself is on screen (its window has 35 px of room for the shadow around it, with the 125 % of this screen).
function Card-At([string]$Name) {
    $r = Get-Rect (Get-Card $Name)
    if ($null -eq $r) { return $null }
    return @{ Left = $r.Left + 35; Top = $r.Top + 35; Right = $r.Right - 35; Bottom = $r.Bottom - 35 }
}
function Describe-Card([string]$Name) { $c = Card-At $Name; if ($null -eq $c) { return 'no card' }; return "at $($c.Left),$($c.Top)" }
function Toggle-Desktop { $shell = New-Object -ComObject Shell.Application; $shell.ToggleDesktop() }
# Whether the pointer at x,y would reach the card: the cards lie under every other window, so a window over them
# (a maximized browser, say) takes the pointer first.
function Card-Reaches([string]$Name, [int]$X, [int]$Y) {
    $p = New-Object DragNative+POINT; $p.X = $X; $p.Y = $Y
    return [DragNative]::WindowFromPoint($p) -eq (Get-Card $Name)
}
# What the pointer would reach at x,y: the window's class and title (to say what stands over the cards).
function Window-At([int]$X, [int]$Y) {
    $p = New-Object DragNative+POINT; $p.X = $X; $p.Y = $Y
    $h = [DragNative]::WindowFromPoint($p)
    $c = New-Object System.Text.StringBuilder 128; $t = New-Object System.Text.StringBuilder 128
    [void][DragNative]::GetClassNameW($h, $c, 128); [void][DragNative]::GetWindowTextW($h, $t, 128)
    return "$c `"$t`""
}
# While the screen is locked, Windows lays a window of its lock screen over everything: the pointer reaches nothing.
function Screen-IsLocked {
    $p = New-Object DragNative+POINT; $p.X = 960; $p.Y = 540
    $c = New-Object System.Text.StringBuilder 128
    [void][DragNative]::GetClassNameW([DragNative]::WindowFromPoint($p), $c, 128)
    return $c.ToString() -eq 'LockScreenBackstopFrame'
}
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
function Get-Place($Section) { $place = (Get-Content $config -Raw | ConvertFrom-Json).$Section.Place; if ($place) { return "$($place.Left),$($place.Top)" } else { return 'nothing' } }

# --- the pointer, as a hand would move it
$margin = 35; $titleInset = 18; $fieldInset = 74      # pixels into the card: a point on its title strip; one on its line to type in
function Point-On([string]$Name, [int]$Inset) { $c = Card-At $Name; return ,@(($c.Left + 80), ($c.Top + $Inset)) }   # each in parentheses: the comma binds tighter than the plus
function Move-Pointer([int]$X, [int]$Y) { [void][DragNative]::SetCursorPos($X, $Y); Start-Sleep -Milliseconds 40 }
function Press-Pointer { [DragNative]::mouse_event(0x0002, 0, 0, 0, [UIntPtr]::Zero); Start-Sleep -Milliseconds 120 }     # left button down
function Release-Pointer { [DragNative]::mouse_event(0x0004, 0, 0, 0, [UIntPtr]::Zero); Start-Sleep -Milliseconds 500 }    # left button up
function Click-Pointer([int]$X, [int]$Y) { Move-Pointer $X $Y; Start-Sleep -Milliseconds 200; Press-Pointer; Release-Pointer }
function Carry-Pointer([int]$FromX, [int]$FromY, [int]$ToX, [int]$ToY) {
    Move-Pointer $FromX $FromY; Start-Sleep -Milliseconds 250
    Press-Pointer
    foreach ($i in 1..12) { Move-Pointer ([int]($FromX + ($ToX - $FromX) * $i / 12)) ([int]($FromY + ($ToY - $FromY) * $i / 12)) }
    Move-Pointer $ToX $ToY
    Release-Pointer
}
function Pointer-IsMove {
    $info = New-Object DragNative+CURSORINFO
    $info.cbSize = [Runtime.InteropServices.Marshal]::SizeOf($info)
    if (-not [DragNative]::GetCursorInfo([ref]$info)) { return $false }
    return $info.hCursor -eq [DragNative]::LoadCursorW([IntPtr]::Zero, [IntPtr]32646)
}
$was = New-Object DragNative+POINT
[void][DragNative]::GetCursorPos([ref]$was)
if (Screen-IsLocked) {
    "skipped: the screen is locked, and the pointer reaches nothing on the desktop until it is unlocked."
    exit 0
}

$base = '{"Version":1,"Edge":"Bottom","ShowMode":"Always","IconSize":48,"Magnification":1.6,"ShowRunningApps":true,"FirstRunDone":true,"Pinned":[{"Target":"C:\\WINDOWS\\explorer.exe","Name":"Explorer"}]'
$toggled = $false      # whether the test minimized the user's windows to reach the cards
try {
    ('{"Version":1,"Items":[' +
        '{"Id":"a6b4c2d1-0000-4000-8000-000000000011","Text":"Buy milk","Done":false,"Created":"2026-12-20T09:00:00+08:00","DoneAt":null},' +
        '{"Id":"a6b4c2d1-0000-4000-8000-000000000012","Text":"Reply to the mail","Done":false,"Created":"2026-12-20T09:05:00+08:00","DoneAt":null}]}') | Set-Content -Encoding UTF8 $todos
    Start-Dock ($base + '}')
    "1. where they go by default: the clock $(Describe-Card 'clock'), the to-do list $(Describe-Card 'todo')   (expected, with the 125 % of this screen: 1530,25 and 1530,285)"

    # --- the cards lie under every other window: what covers them is minimized for the test (the Windows desktop is
    # toggled, as Win+D does), and everything comes back at the end.
    Assert-UserStillAway "step 2"
    $onTitle = Point-On 'clock' $titleInset
    $onField = Point-On 'todo' $fieldInset
    if (-not (Card-Reaches 'clock' $onTitle[0] $onTitle[1])) {
        "   over the cards was: $(Window-At $onTitle[0] $onTitle[1])"
        Toggle-Desktop; $toggled = $true
        Start-Sleep -Milliseconds 2000
        "   the other windows are minimized for this test (they come back at the end)"
    }
    $reaches = (Card-Reaches 'clock' $onTitle[0] $onTitle[1]) -and (Card-Reaches 'todo' $onField[0] $onField[1])
    "   the pointer reaches the clock: $(Card-Reaches 'clock' $onTitle[0] $onTitle[1]), the to-do list: $(Card-Reaches 'todo' $onField[0] $onField[1])   (expected: True, True)"
    if (-not $reaches) { throw "the pointer cannot reach the cards: over the clock is $(Window-At $onTitle[0] $onTitle[1])" }

    # --- the pointer over a title, and over the line to type in
    Move-Pointer $onTitle[0] $onTitle[1]; Start-Sleep -Milliseconds 250
    $overTitle = Pointer-IsMove
    Move-Pointer $onField[0] $onField[1]; Start-Sleep -Milliseconds 250
    $overField = Pointer-IsMove
    $onTodoTitle = Point-On 'todo' $titleInset
    Move-Pointer $onTodoTitle[0] $onTodoTitle[1]; Start-Sleep -Milliseconds 250
    $overTodoTitle = Pointer-IsMove
    "2. the pointer is the four-way one over the clock: $overTitle, over the to-do list's title: $overTodoTitle, over its line to type in: $overField   (expected: True, True, False)"
    # --- the clock carried to the left and down
    $before = Card-At 'clock'
    $dx = -600; $dy = 200
    $from = Point-On 'clock' $titleInset
    Carry-Pointer $from[0] $from[1] ($from[0] + $dx) ($from[1] + $dy)
    $after = Card-At 'clock'
    $todo = Card-At 'todo'
    "3. the clock carried by $dx,$dy px: it was at $($before.Left),$($before.Top) and is at $($after.Left),$($after.Top)   (expected: $($before.Left + $dx),$($before.Top + $dy))"
    "   saved where it was put: $(Get-Place 'WorldClock') (DIPs from the top left of the screen)   (expected: $([int](($before.Left + $dx) * 0.8)),$([int](($before.Top + $dy) * 0.8)))"
    "   the to-do list, moved by nobody, is at $($todo.Left),$($todo.Top)   (expected: $($todo.Left),25: up to the top of the screen)"
    "   as the dock said: $((Log-Lines 'clock: put at' | Select-Object -Last 1).Line -replace '^.*\] ', '')"
    [void](Invoke-Dock @('--snapshot', "$out\g1"))

    # --- after a restart, where it was put. (From here on the test cannot tell whether the user came back: its own
    # input reads as theirs, so the pointer is not touched further than the test needs.)
    Start-Dock ($base + '}')
    $again = Card-At 'clock'
    "4. after a restart the clock is at $($again.Left),$($again.Top)   (expected: $($after.Left),$($after.Top)); the to-do list at $((Card-At 'todo').Left),$((Card-At 'todo').Top)   (expected: at the top of the screen)"

    # --- carried past the edge of the screen: the card stays on it whole (the pointer cannot leave the screen either)
    $from = Point-On 'clock' $titleInset
    Carry-Pointer $from[0] $from[1] ($from[0] - 2000) $from[1]
    $edge = Card-At 'clock'
    "5. carried far past the left edge of the screen: the clock's left edge is at $($edge.Left)   (expected: 0)"

    # --- a press on the line to type in that moves carries the list; the box to type in does not open
    $before = Card-At 'todo'
    $dx = -200; $dy = 300
    $from = Point-On 'todo' $fieldInset
    Carry-Pointer $from[0] $from[1] ($from[0] + $dx) ($from[1] + $dy)
    $after = Card-At 'todo'
    $box = Get-Box
    $boxShown = $box -ne [IntPtr]::Zero -and [DragNative]::IsWindowVisible($box)
    "6. the to-do list carried by $dx,$dy px from its line to type in: it was at $($before.Left),$($before.Top) and is at $($after.Left),$($after.Top)   (expected: $($before.Left + $dx),$($before.Top + $dy))"
    "   the box to type in is open: $boxShown   (expected: False); saved where the list was put: $(Get-Place 'Todo')"

    # --- a click on that line opens the box; Escape closes it
    $on = Point-On 'todo' $fieldInset
    Click-Pointer $on[0] $on[1]
    Start-Sleep -Milliseconds 500
    $box = Get-Box
    $boxShown = $box -ne [IntPtr]::Zero -and [DragNative]::IsWindowVisible($box)
    $edit = if ($boxShown) { [DragNative]::FindWindowExW($box, [IntPtr]::Zero, 'Edit', $null) } else { [IntPtr]::Zero }
    "7. after a click on the line to type in: the box is open: $boxShown   (expected: True)"
    if ($edit -ne [IntPtr]::Zero) {
        [void][DragNative]::PostMessageW($edit, 0x0100, [IntPtr]0x1B, [IntPtr]::Zero)   # Escape
        Start-Sleep -Milliseconds 600
        "   after Escape the box is open: $([DragNative]::IsWindowVisible($box))   (expected: False)"
    }

    # --- back to where the cards go by default, as the menu asks for it
    Invoke-Dock @('--poke', 'place:clock', 'wait:400', 'place:todo', 'wait:600')
    "8. back to the default place: the clock $(Describe-Card 'clock'), the to-do list $(Describe-Card 'todo')   (expected: 1530,25 and 1530,285)"
    "   saved now: clock $(Get-Place 'WorldClock'), to-do list $(Get-Place 'Todo')   (expected: nothing and nothing)"
    [void](Invoke-Dock @('--snapshot', "$out\g2"))

    "--- log ---"
    Select-String -Path $log -Encoding UTF8 -Pattern 'carried|put at|default place|to-do|WARN|ERROR' | ForEach-Object { $_.Line.Substring(0, [Math]::Min(200, $_.Line.Length)) } | Select-Object -Last 24
}
finally {
    if ($toggled) { Toggle-Desktop; "the windows that were minimized are back"; Start-Sleep -Milliseconds 800 }
    [void][DragNative]::SetCursorPos($was.X, $was.Y)   # the pointer back where the user left it
    Restore-UserDock
}
