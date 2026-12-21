# Test of carrying the cards on our own desktop, on the published build, with the real pointer (input is injected, as a
# mouse would send it): over a card's title the pointer is the four-way "move" one, over a day of the calendar it is
# not; pressed on a title and moved, the card follows and stays where it is let go; where it was put is in the configuration
# and the card is there again after a restart; the calendar, moved by nobody, takes the clock's column once the clock
# was carried away; carried past the edge of the screen the card stays on it whole; a click on a day of the calendar
# chooses it; and "back to the default place" puts both cards at the top right again.
# It moves the real pointer, so it runs only once the user has been away for a few minutes; the cards lie under every
# other window, so when a window covers them the test minimizes the windows (the desktop is toggled, as Win+D does)
# and brings them back at the end; and once it has begun it can no longer tell that the user came back (its own input
# reads as theirs), so it is short. Runs the dock with a configuration of the test's own; the user's is never touched
# (see test-config.ps1).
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

Add-Type -TypeDefinition @'
using System; using System.Runtime.InteropServices;
public static class DragNative {
    [StructLayout(LayoutKind.Sequential)] public struct RECT { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] public struct POINT { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] public struct CURSORINFO { public int cbSize, flags; public IntPtr hCursor; public POINT pt; }
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr FindWindowW(string cls, string title);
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
# Pixels into a card: a point on its title strip. The day of the calendar the test points at is taken as a share of the
# card: the Thursday of its second week (a day of the month, whatever the month and the scaling: the second week's days
# are between the 2nd and the 14th).
$margin = 35; $titleInset = 18
function Point-On([string]$Name, [int]$InsetX, [int]$InsetY) { $c = Card-At $Name; return ,@(($c.Left + $InsetX), ($c.Top + $InsetY)) }   # each in parentheses: the comma binds tighter than the plus
function Point-OnTitle([string]$Name) { Point-On $Name 80 $titleInset }
function Point-OnADay([string]$Name) { $c = Card-At $Name; return ,@(($c.Left + [int](($c.Right - $c.Left) * 0.55)), ($c.Top + [int](($c.Bottom - $c.Top) * 0.45))) }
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
    Start-Dock ($base + '}')
    $clock = Card-At 'clock'; $calendar = Card-At 'calendar'
    # Where the calendar goes once the clock's column is its own: the clock's left edge, less the calendar's own width.
    $calendarColumn = $clock.Left + ($clock.Right - $clock.Left) - ($calendar.Right - $calendar.Left)
    "1. where they go by default: the clock $(Describe-Card 'clock'), the calendar $(Describe-Card 'calendar')   (expected, with the 125 % of this screen: 1530,25 and 1140,25)"

    # --- the cards lie under every other window: what covers them is minimized for the test (the Windows desktop is
    # toggled, as Win+D does), and everything comes back at the end.
    Assert-UserStillAway "step 2"
    $onTitle = Point-OnTitle 'clock'
    $onCalendar = Point-OnTitle 'calendar'
    if (-not ((Card-Reaches 'clock' $onTitle[0] $onTitle[1]) -and (Card-Reaches 'calendar' $onCalendar[0] $onCalendar[1]))) {
        "   over the clock was: $(Window-At $onTitle[0] $onTitle[1]); over the calendar: $(Window-At $onCalendar[0] $onCalendar[1])"
        Toggle-Desktop; $toggled = $true
        Start-Sleep -Milliseconds 2000
        "   the other windows are minimized for this test (they come back at the end)"
    }
    $reaches = (Card-Reaches 'clock' $onTitle[0] $onTitle[1]) -and (Card-Reaches 'calendar' $onCalendar[0] $onCalendar[1])
    "   the pointer reaches the clock: $(Card-Reaches 'clock' $onTitle[0] $onTitle[1]), the calendar: $(Card-Reaches 'calendar' $onCalendar[0] $onCalendar[1])   (expected: True, True)"
    if (-not $reaches) { throw "the pointer cannot reach the cards: over the clock is $(Window-At $onTitle[0] $onTitle[1])" }

    # --- the pointer over a title, and over a day of the calendar
    Move-Pointer $onTitle[0] $onTitle[1]; Start-Sleep -Milliseconds 250
    $overTitle = Pointer-IsMove
    Move-Pointer $onCalendar[0] $onCalendar[1]; Start-Sleep -Milliseconds 250
    $overCalendar = Pointer-IsMove
    $onDay = Point-OnADay 'calendar'
    Move-Pointer $onDay[0] $onDay[1]; Start-Sleep -Milliseconds 250
    $overDay = Pointer-IsMove
    "2. the pointer is the four-way one over the clock's title: $overTitle, over the calendar's title: $overCalendar, over one of its days: $overDay   (expected: True, True, False)"
    # --- the clock carried to the left and down; the calendar takes the column that is now empty
    $before = Card-At 'clock'
    $dx = -600; $dy = 200
    $from = Point-OnTitle 'clock'
    Carry-Pointer $from[0] $from[1] ($from[0] + $dx) ($from[1] + $dy)
    $after = Card-At 'clock'
    $calendar = Card-At 'calendar'
    "3. the clock carried by $dx,$dy px: it was at $($before.Left),$($before.Top) and is at $($after.Left),$($after.Top)   (expected: $($before.Left + $dx),$($before.Top + $dy))"
    "   saved where it was put: $(Get-Place 'WorldClock') (DIPs from the top left of the screen)   (expected: $([int](($before.Left + $dx) * 0.8)),$([int](($before.Top + $dy) * 0.8)))"
    "   the calendar, moved by nobody, is at $($calendar.Left),$($calendar.Top)   (expected: $calendarColumn,25: it takes the clock's column)"
    "   as the dock said: $((Log-Lines 'clock: put at' | Select-Object -Last 1).Line -replace '^.*\] ', '')"
    [void](Invoke-Dock @('--snapshot', "$out\g1"))

    # --- after a restart, where it was put. (From here on the test cannot tell whether the user came back: its own
    # input reads as theirs, so the pointer is not touched further than the test needs.)
    Start-Dock ($base + '}')
    $again = Card-At 'clock'
    $calendar = Card-At 'calendar'
    "4. after a restart the clock is at $($again.Left),$($again.Top)   (expected: $($after.Left),$($after.Top)); the calendar at $($calendar.Left),$($calendar.Top)   (expected: $calendarColumn,25)"

    # --- carried past the edge of the screen: the card stays on it whole (the pointer cannot leave the screen either)
    $from = Point-OnTitle 'clock'
    Carry-Pointer $from[0] $from[1] ($from[0] - 2000) $from[1]
    $edge = Card-At 'clock'
    "5. carried far past the left edge of the screen: the clock's left edge is at $($edge.Left)   (expected: 0)"

    # --- the calendar carried by its title follows and stays; a click on one of its days chooses it
    $before = Card-At 'calendar'
    $dx = -200; $dy = 300
    $from = Point-OnTitle 'calendar'
    Carry-Pointer $from[0] $from[1] ($from[0] + $dx) ($from[1] + $dy)
    $after = Card-At 'calendar'
    "6. the calendar carried by $dx,$dy px: it was at $($before.Left),$($before.Top) and is at $($after.Left),$($after.Top)   (expected: $($before.Left + $dx),$($before.Top + $dy))"
    "   saved where it was put: $(Get-Place 'Calendar')"
    $on = Point-OnADay 'calendar'
    Click-Pointer $on[0] $on[1]
    Start-Sleep -Milliseconds 500
    $chosen = Log-Lines 'calendar: .* chosen' | Select-Object -Last 1
    "7. after a click on a day: $((if ($chosen) { $chosen.Line -replace '^.*\] ', '' } else { 'nothing in the log' }))   (expected: a line saying that a day was chosen)"

    # --- back to where the cards go by default, as the menu asks for it
    Invoke-Dock @('--poke', 'place:clock', 'wait:400', 'place:calendar', 'wait:600')
    "8. back to the default place: the clock $(Describe-Card 'clock'), the calendar $(Describe-Card 'calendar')   (expected: 1530,25 and 1140,25)"
    "   saved now: clock $(Get-Place 'WorldClock'), calendar $(Get-Place 'Calendar')   (expected: nothing and nothing)"
    [void](Invoke-Dock @('--snapshot', "$out\g2"))

    "--- log ---"
    Select-String -Path $log -Encoding UTF8 -Pattern 'carried|put at|default place|chosen|WARN|ERROR' | ForEach-Object { $_.Line.Substring(0, [Math]::Min(200, $_.Line.Length)) } | Select-Object -Last 24
}
finally {
    if ($toggled) { Toggle-Desktop; "the windows that were minimized are back"; Start-Sleep -Milliseconds 800 }
    [void][DragNative]::SetCursorPos($was.X, $was.Y)   # the pointer back where the user left it
    Restore-UserDock
}
