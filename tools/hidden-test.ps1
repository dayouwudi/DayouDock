# Interaction test for an app that is running but shows no window, on the published build: an app closed to its
# tray icon hides its main window instead of ending, and a click on its icon must show that window, not start a second
# copy of the program (WeChat offers a new login for another account, 2026-12-23). One Character Map is opened and its
# window is hidden the way such an app does; after a click the same process must be in front with its window shown, and
# no second Character Map may exist. Then, with the program ended, a click must start it as before. The user's own
# configuration is never touched (see test-config.ps1); the Character Maps the test started are closed again.
param([string]$Exe = '', [switch]$Always)
$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [Text.Encoding]::UTF8
$root = (Resolve-Path "$PSScriptRoot\..").Path
if (-not $Exe) { $Exe = if (Test-Path "$root\dist\DayouDock.exe") { "$root\dist\DayouDock.exe" } else { "$root\src\DayouDock\bin\Release\net10.0-windows\win-x64\DayouDock.exe" } }
$out = "$PSScriptRoot\out"
[void][IO.Directory]::CreateDirectory($out)
Get-ChildItem $out -Filter 'h[0-9]*-*.png' -ErrorAction SilentlyContinue | Remove-Item
. "$PSScriptRoot\test-config.ps1"
Assert-UserAway -Always:$Always

Add-Type -TypeDefinition @'
using System; using System.Text; using System.Runtime.InteropServices;
public static class HiddenTestNative {
    [StructLayout(LayoutKind.Sequential)] public struct RECT { public int L, T, R, B; }
    [StructLayout(LayoutKind.Sequential)] public struct POINT { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] public struct WP { public int Length, Flags, ShowCmd; public POINT Min, Max; public RECT Normal; }
    [DllImport("user32.dll")] public static extern bool IsIconic(IntPtr h);
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h, int cmd);
    [DllImport("user32.dll")] public static extern bool GetWindowPlacement(IntPtr h, ref WP p);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr FindWindowW(string cls, string title);
    [DllImport("user32.dll")] public static extern IntPtr SetThreadDpiAwarenessContext(IntPtr ctx);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
    public static string State(IntPtr h) {
        WP p = new WP(); p.Length = Marshal.SizeOf(p); GetWindowPlacement(h, ref p);
        return string.Format("visible {0} iconic {1} in front {2} normal {3}x{4}", IsWindowVisible(h), IsIconic(h), GetForegroundWindow() == h, p.Normal.R - p.Normal.L, p.Normal.B - p.Normal.T);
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
    [DllImport("user32.dll")] public static extern IntPtr WindowFromPoint(POINT p);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetClassNameW(IntPtr h, StringBuilder s, int n);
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
    Start-Sleep -Milliseconds 1500   # let it finish its first layout before anything is done to the window
    if ($fresh.Count -eq 0) { throw 'Character Map did not show a window' }
    return $fresh[0]
}
function Count-Maps { return @(Get-Process charmap -ErrorAction SilentlyContinue).Count }
function Click-Tile { param([int]$X, [int]$Y)
    [void](Invoke-Dock @('--poke', "move:$X,$Y", 'wait:150', "down:$X,$Y", "up:$X,$Y", 'wait:1500'))
}
# Where the second icon (Character Map) is, in window pixels, from the dock's own numbers: shadow 20 + plate side 22
# + one slot of 64 + 11 DIP + half an icon; the icon row's centre 62 DIP above the window's bottom edge. Magnification is
# off in this test's configuration on purpose (see switch-test.ps1).
function Tile-Point {
    $scale = 0.0
    foreach ($line in (Get-Content $log)) { if ($line -match 'ready in .* dpi ([0-9.]+),') { $scale = [double]$Matches[1] } }
    if ($scale -eq 0.0) { throw 'no scale in the dock log' }
    $Px = { param([double]$dip) [int][Math]::Round($dip * $scale) }
    $r = [HiddenTestNative]::DockRect()
    $x = (& $Px 42) + (& $Px 75) + (& $Px 32)
    $y = ($r.B - $r.T) - (& $Px 62)
    return @($x, $y, $scale, ($r.R - $r.L), ($r.B - $r.T))
}

$maps = @()
$failures = 0
function Check { param([string]$What, [bool]$Ok, [string]$Seen)
    if ($Ok) { "ok    $What" } else { "FAIL  $What   (seen: $Seen)"; $script:failures++ }
}
try {
    # Explorer and Character Map on the dock; magnification off (see Tile-Point).
    '{"Version":1,"Edge":"Bottom","ShowMode":"Always","IconSize":64,"Magnification":1.0,"ShowRunningApps":true,"FirstRunDone":true,"Pinned":[' +
        '{"Target":"C:\\WINDOWS\\explorer.exe","Name":"Explorer"},' +
        '{"Target":"C:\\WINDOWS\\system32\\charmap.exe","Name":"Character Map"}]}' | Set-Content -Encoding UTF8 $config
    Start-Dock
    "the screen is locked: $([HiddenTestNative]::Locked())   (then no window gets to the front: 'in front' below cannot be verified)"

    # 1. The program runs, its window is hidden (closed to the tray): a click shows that window and starts nothing.
    $map = Start-Map
    $maps = @($map)
    $h = $map.MainWindowHandle
    "Character Map opened: pid $($map.Id), window $h"
    [void][HiddenTestNative]::ShowWindow($h, 0)   # SW_HIDE, what an app does when it is closed to its tray icon
    Start-Sleep -Milliseconds 1500                # the dock's scan must have dropped the window by now
    "hidden window: $([HiddenTestNative]::State($h))   (expected visible False)"
    $pt = Tile-Point
    $x = $pt[0]; $y = $pt[1]
    "scale $($pt[2]), window $($pt[3])x$($pt[4]): the Character Map icon at $x,$y in the dock window"
    $before = Count-Maps
    Click-Tile $x $y
    $after = Count-Maps
    $state = [HiddenTestNative]::State($h)
    "after a click: $state   (expected visible True iconic False in front True)"
    "Character Map processes: $before before the click, $after after   (expected the same: no second copy)"
    Check 'the hidden window is shown again' ([HiddenTestNative]::IsWindowVisible($h)) $state
    Check 'it is not minimized' (-not [HiddenTestNative]::IsIconic($h)) $state
    Check 'no second copy was started' ($after -eq $before) "$before -> $after"
    Check 'it is in front' ([HiddenTestNative]::GetForegroundWindow() -eq $h) $state
    $line = @(Select-String -Path $log -Encoding UTF8 -Pattern 'keeps one hidden; showing' | ForEach-Object { $_.Line })
    Check 'the log says so' ($line.Count -eq 1) ($line -join ' | ')
    [void](Invoke-Dock @('--snapshot', "$out\h1-shown-again"))

    # 2. Shown again, the icon behaves as for any running app: a click on the minimized window restores it.
    [void][HiddenTestNative]::ShowWindow($h, 6)
    Start-Sleep -Milliseconds 1200
    Click-Tile $x $y
    $state = [HiddenTestNative]::State($h)
    "minimized, then a click: $state   (expected visible True iconic False in front True)"
    Check 'the minimized window is restored' ((-not [HiddenTestNative]::IsIconic($h)) -and [HiddenTestNative]::IsWindowVisible($h)) $state
    Check 'still one Character Map' ((Count-Maps) -eq $before) (Count-Maps)

    # 3. The program ended: a click starts it, as before.
    $p = Get-Process -Id $map.Id -ErrorAction SilentlyContinue
    if ($p) { [void]$p.CloseMainWindow(); Start-Sleep -Milliseconds 1200; if (-not $p.HasExited) { $p.Kill() } }
    Start-Sleep -Milliseconds 1200
    $maps = @()
    "Character Maps after it was closed: $(Count-Maps)   (expected 0)"
    $launched = @()
    $before = Count-Maps
    Click-Tile $x $y
    $sw = [Diagnostics.Stopwatch]::StartNew()
    while ($sw.ElapsedMilliseconds -lt 10000 -and $launched.Count -eq 0) {
        $launched = @(Get-Process charmap -ErrorAction SilentlyContinue)
        if ($launched.Count -eq 0) { Start-Sleep -Milliseconds 100 }
    }
    "a click with the program ended: $(Count-Maps) Character Map now, window $($launched[0].MainWindowHandle)   (expected 1, and a window)"
    Check 'a click starts the program when none runs' ($launched.Count -eq 1 -and $launched[0].MainWindowHandle -ne [IntPtr]::Zero) (Count-Maps)
    $maps = $launched
    $line = @(Select-String -Path $log -Encoding UTF8 -Pattern "launch of 'Character Map'" | ForEach-Object { $_.Line })
    Check 'the log says it launched' ($line.Count -eq 1) ($line -join ' | ')

    "--- dock log: the clicks ---"
    Select-String -Path $log -Encoding UTF8 -Pattern 'switch to window|click on|keeps one hidden|launch of|WARN|ERROR' | ForEach-Object { $_.Line.Substring(0, [Math]::Min(220, $_.Line.Length)) }
    if ($failures -gt 0) { "$failures FAILED"; exit 1 } else { "all passed"; exit 0 }
}
finally {
    foreach ($m in $maps) { $p = Get-Process -Id $m.Id -ErrorAction SilentlyContinue; if ($p) { [void]$p.CloseMainWindow() } }
    if ($maps.Count -gt 0) { Start-Sleep -Milliseconds 1200 }
    foreach ($m in $maps) { $p = Get-Process -Id $m.Id -ErrorAction SilentlyContinue; if ($p -and -not $p.HasExited) { $p.Kill() } }
    "Character Maps started by the test: $($maps.Count), closed again"
    Restore-UserDock
}
