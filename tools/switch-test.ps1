# Interaction test for switching to a running app that has several windows, on the published build. Two Character
# Map windows are opened, one big and one small; both are minimized; a click on the app's icon must bring the big one
# up, even after the small one was in front last (the Teams "meeting compact view" trap, 2026-12-21). Then two big
# windows: the one in front last wins. The user's own configuration is never touched (see test-config.ps1); the
# Character Maps the test started are closed again (only those processes).
param([string]$Exe = '', [switch]$Always)
$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [Text.Encoding]::UTF8
$root = (Resolve-Path "$PSScriptRoot\..").Path
if (-not $Exe) { $Exe = if (Test-Path "$root\dist\DayouDock.exe") { "$root\dist\DayouDock.exe" } else { "$root\src\DayouDock\bin\Release\net10.0-windows\win-x64\DayouDock.exe" } }
$out = "$PSScriptRoot\out"
[void][IO.Directory]::CreateDirectory($out)
Get-ChildItem $out -Filter 's[0-9]*-*.png' -ErrorAction SilentlyContinue | Remove-Item
. "$PSScriptRoot\test-config.ps1"
Assert-UserAway -Always:$Always

Add-Type -TypeDefinition @'
using System; using System.Text; using System.Runtime.InteropServices;
public static class SwitchTestNative {
    [StructLayout(LayoutKind.Sequential)] public struct RECT { public int L, T, R, B; }
    [StructLayout(LayoutKind.Sequential)] public struct POINT { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] public struct WP { public int Length, Flags, ShowCmd; public POINT Min, Max; public RECT Normal; }
    [DllImport("user32.dll")] public static extern bool IsIconic(IntPtr h);
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h, int cmd);
    [DllImport("user32.dll")] public static extern bool MoveWindow(IntPtr h, int x, int y, int w, int hgt, bool repaint);
    [DllImport("user32.dll")] public static extern bool GetWindowPlacement(IntPtr h, ref WP p);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr FindWindowW(string cls, string title);
    [DllImport("user32.dll")] public static extern IntPtr SetThreadDpiAwarenessContext(IntPtr ctx);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] public static extern IntPtr WindowFromPoint(POINT p);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetClassNameW(IntPtr h, StringBuilder s, int n);
    public static string State(IntPtr h) {
        WP p = new WP(); p.Length = Marshal.SizeOf(p); GetWindowPlacement(h, ref p);
        return string.Format("iconic {0} in front {1} normal {2}x{3}", IsIconic(h), GetForegroundWindow() == h, p.Normal.R - p.Normal.L, p.Normal.B - p.Normal.T);
    }
    public static RECT DockRect() {
        // Physical pixels, whatever the scaling: the thread says it is per-monitor DPI aware before it asks.
        IntPtr old = SetThreadDpiAwarenessContext(new IntPtr(-4));
        RECT r; GetWindowRect(FindWindowW("DayouDock.LayeredWindow", "DayouDock"), out r);
        SetThreadDpiAwarenessContext(old);
        return r;
    }
    public static bool Locked() {
        POINT p = new POINT(); p.X = 960; p.Y = 540;
        StringBuilder s = new StringBuilder(128);
        GetClassNameW(WindowFromPoint(p), s, 128);
        return s.ToString() == "LockScreenBackstopFrame";
    }
}
'@

function Invoke-Dock { param([string[]]$DockArgs)
    $p = Start-Process -FilePath $Exe -ArgumentList $DockArgs -Wait -PassThru -WindowStyle Hidden
    if ($p.ExitCode -ne 0) { "   (diagnostics exit code $($p.ExitCode): see $(Join-Path $env:TEMP 'glassdock-diagnostics.log'))" }
}
function Start-Dock {
    Get-Process DayouDock -ErrorAction SilentlyContinue | Stop-Process -Force
    Start-Sleep -Milliseconds 500
    Remove-Item $log -ErrorAction SilentlyContinue
    Start-Process -FilePath $Exe
    $sw = [Diagnostics.Stopwatch]::StartNew()
    while ($sw.ElapsedMilliseconds -lt 20000) {
        if ((Test-Path $log) -and (Select-String -Path $log -Pattern 'ready in' -Quiet)) { break }
        Start-Sleep -Milliseconds 50
    }
    "dock started: $($sw.ElapsedMilliseconds -lt 20000)"
    Start-Sleep -Milliseconds 2500
}
function Start-Map {
    $before = @(Get-Process charmap -ErrorAction SilentlyContinue | ForEach-Object { $_.Id })
    Start-Process -FilePath (Join-Path $env:WINDIR 'System32\charmap.exe') | Out-Null
    $sw = [Diagnostics.Stopwatch]::StartNew()
    $fresh = @()
    while ($sw.ElapsedMilliseconds -lt 15000) {
        $fresh = @(Get-Process charmap -ErrorAction SilentlyContinue | Where-Object { $before -notcontains $_.Id -and $_.MainWindowHandle -ne [IntPtr]::Zero })
        if ($fresh.Count -gt 0) { break }
        Start-Sleep -Milliseconds 100
    }
    Start-Sleep -Milliseconds 1500   # let it finish its first layout before the window is moved
    if ($fresh.Count -eq 0) { throw 'Character Map did not show a window' }
    return $fresh[0]
}
function Click-Tile { param([int]$X, [int]$Y)
    [void](Invoke-Dock @('--poke', "move:$X,$Y", 'wait:150', "down:$X,$Y", "up:$X,$Y", 'wait:1500'))
}
# Where the second icon (Character Map) is, in window pixels, from the dock's own numbers: shadow 20 + plate side 22
# + one slot of 64 + 11 DIP + half an icon; the icon row's centre 62 DIP above the window's bottom edge. Magnification is
# off in this test's configuration on purpose: with it on, a synthesized move enlarges icons and pushes their neighbours
# before the leave that follows at once, and a sweep of moves then hits icons one slot off (2026-12-21 night).
function Tile-Point {
    $scale = 0.0
    foreach ($line in (Get-Content $log)) { if ($line -match 'ready in .* dpi ([0-9.]+),') { $scale = [double]$Matches[1] } }
    if ($scale -eq 0.0) { throw 'no scale in the dock log' }
    $Px = { param([double]$dip) [int][Math]::Round($dip * $scale) }
    $r = [SwitchTestNative]::DockRect()
    $x = (& $Px 42) + (& $Px 75) + (& $Px 32)
    $y = ($r.B - $r.T) - (& $Px 62)
    return @($x, $y, $scale, ($r.R - $r.L), ($r.B - $r.T))
}

$maps = @()
try {
    # Explorer and Character Map on the dock; running apps shown; magnification off (see Tile-Point).
    '{"Version":1,"Edge":"Bottom","ShowMode":"Always","IconSize":64,"Magnification":1.0,"ShowRunningApps":true,"FirstRunDone":true,"Pinned":[' +
        '{"Target":"C:\\WINDOWS\\explorer.exe","Name":"Explorer"},' +
        '{"Target":"C:\\WINDOWS\\system32\\charmap.exe","Name":"Character Map"}]}' | Set-Content -Encoding UTF8 $config
    Start-Dock
    "the screen is locked: $([SwitchTestNative]::Locked())   (then no window gets to the front: 'in front' below cannot be verified)"
    $maps = @((Start-Map), (Start-Map))
    $big = $maps[0].MainWindowHandle
    $small = $maps[1].MainWindowHandle
    "two Character Maps opened: $($maps[0].Id) and $($maps[1].Id)"
    [void][SwitchTestNative]::MoveWindow($big, 100, 100, 1100, 760, $true)
    [void][SwitchTestNative]::MoveWindow($small, 300, 300, 360, 420, $true)
    Start-Sleep -Milliseconds 600
    "big window before:   $([SwitchTestNative]::State($big))   (expected normal about 1100x760)"
    "small window before: $([SwitchTestNative]::State($small))   (expected normal about 360x420 or its minimum)"

    $pt = Tile-Point
    $x = $pt[0]; $y = $pt[1]
    "scale $($pt[2]), window $($pt[3])x$($pt[4]): the Character Map icon at $x,$y in the dock window"

    # Both minimized: a click brings up the big one.
    [void][SwitchTestNative]::ShowWindow($big, 6)
    [void][SwitchTestNative]::ShowWindow($small, 6)
    Start-Sleep -Milliseconds 1200
    Click-Tile $x $y
    "after a click, big window:   $([SwitchTestNative]::State($big))   (expected iconic False in front True)"
    "after a click, small window: $([SwitchTestNative]::State($small))   (expected iconic True in front False)"
    [void](Invoke-Dock @('--snapshot', "$out\s1-big-up"))

    # The small one was in front last (it was restored a moment ago, as the dock itself did with Teams): a click
    # still brings the big one.
    [void][SwitchTestNative]::ShowWindow($small, 9)
    Start-Sleep -Milliseconds 1200
    [void][SwitchTestNative]::ShowWindow($big, 6)
    [void][SwitchTestNative]::ShowWindow($small, 6)
    Start-Sleep -Milliseconds 1200
    Click-Tile $x $y
    "after the small one was in front last, big window:   $([SwitchTestNative]::State($big))   (expected iconic False in front True)"
    "after the small one was in front last, small window: $([SwitchTestNative]::State($small))   (expected iconic True in front False)"

    # Two big windows: the one in front last wins. The small one is grown and brought to the front, then both are
    # minimized again; the grown one must come up.
    [void][SwitchTestNative]::ShowWindow($small, 9)
    Start-Sleep -Milliseconds 800
    [void][SwitchTestNative]::MoveWindow($small, 120, 120, 1050, 720, $true)
    Start-Sleep -Milliseconds 600
    "grown window before: $([SwitchTestNative]::State($small))   (expected in front True, normal about 1050x720)"
    [void][SwitchTestNative]::ShowWindow($big, 6)
    [void][SwitchTestNative]::ShowWindow($small, 6)
    Start-Sleep -Milliseconds 1200
    Click-Tile $x $y
    "two big windows, the grown one in front last: grown window $([SwitchTestNative]::State($small))   (expected iconic False in front True)"
    "two big windows, the grown one in front last: big window   $([SwitchTestNative]::State($big))   (expected iconic True in front False)"
    [void](Invoke-Dock @('--snapshot', "$out\s2-grown-up"))

    "--- dock log: the switches ---"
    Select-String -Path $log -Encoding UTF8 -Pattern 'switch to window|click on|WARN|ERROR' | ForEach-Object { $_.Line.Substring(0, [Math]::Min(200, $_.Line.Length)) }
}
finally {
    foreach ($m in $maps) { $p = Get-Process -Id $m.Id -ErrorAction SilentlyContinue; if ($p) { [void]$p.CloseMainWindow() } }
    if ($maps.Count -gt 0) { Start-Sleep -Milliseconds 1200 }
    foreach ($m in $maps) { $p = Get-Process -Id $m.Id -ErrorAction SilentlyContinue; if ($p -and -not $p.HasExited) { $p.Kill() } }
    "Character Maps started by the test: $($maps.Count), closed again"
    Restore-UserDock
}
