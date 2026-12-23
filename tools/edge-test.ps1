# The edge strip: while the dock is hidden by edge hiding (or by a window), a strip along the bottom edge of the screen
# feels the pointer, as long as the dock, although nothing is to be seen there (its picture is at an opacity of
# 1/255). A pointer that rests in the strip brings the dock out without a click, and the dock stays out while the
# pointer rests there; a pass along the edge is gone before the dwell is over and brings nothing out; the taskbar
# does not slide out under it, and the edge beyond the strip's ends is left to the taskbar; once the taskbar has been
# out and parks again, the strip is above it still and the very last row of the screen under the dock still brings the
# dock out; once the pointer leaves the strip and the dock, the dock goes back; when the taskbar is called on
# purpose at the end of the edge, the strip steps aside for as long as it is out (a pointer walking along the edge
# to the taskbar brings nothing out over it) and is back above it once it parks; and the strip
# costs nothing while idle. A touch or a click as a message does nothing: the pointer is not really there. Bringing
# the dock out needs the real pointer, so that step moves it with SetCursorPos (which is not input: the check that
# the user is away is not disturbed) and is skipped while the screen is locked. The dock runs with a configuration of
# the test's own (see test-config.ps1); the user's is never touched.
param([switch]$Always)
$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [Text.Encoding]::UTF8
$root = (Resolve-Path "$PSScriptRoot\..").Path
$exe = if (Test-Path "$root\dist\DayouDock.exe") { "$root\dist\DayouDock.exe" } else { "$root\src\DayouDock\bin\Release\net10.0-windows\win-x64\DayouDock.exe" }
$out = "$PSScriptRoot\out"
[void][IO.Directory]::CreateDirectory($out)
. "$PSScriptRoot\test-config.ps1"
Assert-UserAway -Always:$Always

Add-Type -TypeDefinition @'
using System; using System.Runtime.InteropServices;
public struct EdgeRect { public int Left, Top, Right, Bottom; }
public struct EdgePoint { public int X, Y; }
public static class EdgeNative {
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr FindWindowW(string className, string title);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out EdgeRect r);
    [DllImport("user32.dll")] public static extern bool PostMessageW(IntPtr h, int msg, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] public static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] public static extern bool GetCursorPos(out EdgePoint p);
    [DllImport("user32.dll")] public static extern IntPtr WindowFromPoint(EdgePoint p);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetClassNameW(IntPtr h, System.Text.StringBuilder name, int size);
    [DllImport("user32.dll")] public static extern IntPtr SetThreadDpiAwarenessContext(IntPtr ctx);
    [DllImport("user32.dll")] public static extern IntPtr GetWindow(IntPtr h, uint cmd);
    [StructLayout(LayoutKind.Sequential)] public struct EdgeFlash { public uint cbSize; public IntPtr hwnd; public uint flags, count, timeout; }
    [DllImport("user32.dll")] public static extern bool FlashWindowEx(ref EdgeFlash info);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] public static extern IntPtr CreateWindowExW(uint ex, string cls, string title, uint style, int x, int y, int w, int h, IntPtr parent, IntPtr menu, IntPtr inst, IntPtr param);
    [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h, int cmd);
    [DllImport("user32.dll")] public static extern bool DestroyWindow(IntPtr h);
    [DllImport("user32.dll")] public static extern bool IsIconic(IntPtr h);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr GetModuleHandleW(string name);
    [DllImport("user32.dll")] public static extern void keybd_event(byte key, byte scan, uint flags, UIntPtr extra);
    public static void Tap(byte key) { keybd_event(key, 0, 0, UIntPtr.Zero); System.Threading.Thread.Sleep(40); keybd_event(key, 0, 2, UIntPtr.Zero); }
    // A background application that flashes its button. Its window lives on a thread of its own with a message loop,
    // as a real one does: the taskbar only takes notice of a flash from a thread that keeps pumping messages
    // (2026-12-23: a window on PowerShell's own thread, pumped for 400 ms, flashed but neither the taskbar nor the
    // shell hook heard of it; 2.5 s of pumping were enough). FLASHW_ALL | FLASHW_TIMERNOFG bring the auto-hidden
    // taskbar out. The window is shown minimized, then flashed 2.5 s later; StopFlashing ends the thread.
    [StructLayout(LayoutKind.Sequential)] public struct EdgeMsg { public IntPtr hwnd; public uint message; public IntPtr w, l; public uint time; public int x, y; }
    [DllImport("user32.dll")] public static extern bool PeekMessageW(out EdgeMsg m, IntPtr h, uint min, uint max, uint remove);
    [DllImport("user32.dll")] public static extern bool TranslateMessage(ref EdgeMsg m);
    [DllImport("user32.dll")] public static extern IntPtr DispatchMessageW(ref EdgeMsg m);
    static IntPtr s_flash = IntPtr.Zero; static bool s_flashStop;
    static void Pump(int ms) { int end = Environment.TickCount + ms; EdgeMsg m; while (Environment.TickCount < end) { while (PeekMessageW(out m, IntPtr.Zero, 0, 0, 1)) { TranslateMessage(ref m); DispatchMessageW(ref m); } System.Threading.Thread.Sleep(10); } }
    static void FlashThread() {
        IntPtr h = CreateWindowExW(0x40000 | 0x8000000, "STATIC", "edge test flash", 0xCF0000, 1200, 200, 200, 100, IntPtr.Zero, IntPtr.Zero, GetModuleHandleW(null), IntPtr.Zero);
        ShowWindow(h, 7);
        s_flash = h;
        Pump(2500);
        EdgeFlash f = new EdgeFlash(); f.cbSize = (uint)Marshal.SizeOf(typeof(EdgeFlash)); f.hwnd = h; f.flags = 15; f.count = 0; f.timeout = 0;
        FlashWindowEx(ref f);
        while (!s_flashStop) Pump(50);
        DestroyWindow(h); s_flash = IntPtr.Zero;
    }
    public static IntPtr MakeFlashing() {
        s_flashStop = false; s_flash = IntPtr.Zero;
        System.Threading.Thread t = new System.Threading.Thread(FlashThread); t.IsBackground = true; t.Start();
        int end = Environment.TickCount + 5000;
        while (s_flash == IntPtr.Zero && Environment.TickCount < end) System.Threading.Thread.Sleep(20);
        return s_flash;
    }
    public static void StopFlashing() { s_flashStop = true; }
}
'@
Add-Type -AssemblyName System.Windows.Forms
Add-Type -AssemblyName System.Drawing

function Invoke-Dock { param([string[]]$DockArgs)
    $p = Start-Process -FilePath $exe -ArgumentList $DockArgs -Wait -PassThru -WindowStyle Hidden
    return $p.ExitCode
}
function Wait-Log { param([string]$Pattern, [int]$TimeoutMs = 15000)
    $sw = [Diagnostics.Stopwatch]::StartNew()
    while ($sw.ElapsedMilliseconds -lt $TimeoutMs) {
        if ((Test-Path $log) -and (Select-String -Path $log -Pattern $Pattern -Quiet)) { return $true }
        Start-Sleep -Milliseconds 100
    }
    return $false
}
function Get-Visibility { (Select-String -Path $log -Pattern 'visibility -> ' | Select-Object -Last 1).Line }
function Get-SummonsCount { @(Select-String -Path $log -Pattern 'edge strip: the dock comes out').Count }
function Get-EdgeWindow { [EdgeNative]::FindWindowW('DayouDock.LayeredWindow', 'DayouDock.Edge') }
function Get-Rect($h) { $r = New-Object EdgeRect; if ($h -ne [IntPtr]::Zero) { [void][EdgeNative]::GetWindowRect($h, [ref]$r) }; return $r }
function Get-TaskbarRect { Get-Rect ([EdgeNative]::FindWindowW('Shell_TrayWnd', $null)) }
# What the strip reports when asked for a picture: "(window {...}, visible True, pointer out, not waiting)".
function Get-EdgePicture { param([string]$Name)
    [void](Invoke-Dock @('--esnapshot', "$out\$Name"))
    $line = (Select-String -Path $log -Pattern 'edge strip: picture saved' | Select-Object -Last 1).Line
    $i = $line.IndexOf('(window'); if ($i -lt 0) { return 'no picture' }
    return $line.Substring($i)
}
# The greatest opacity in the strip's picture: the eye makes out nothing at 1/255, and a pixel at 0 would let the pointer through.
function Get-MaxOpacity { param([string]$Path)
    $bmp = [Drawing.Bitmap]::FromFile($Path)
    try {
        $max = 0
        for ($y = 0; $y -lt $bmp.Height; $y += 3) { for ($x = 0; $x -lt $bmp.Width; $x += 5) { $a = $bmp.GetPixel($x, $y).A; if ($a -gt $max) { $max = $a } } }
        return $max
    } finally { $bmp.Dispose() }
}
# A touch is a WM_MOUSEMOVE at the centre of the strip, a click the button up there: messages, so they also work while the screen is locked.
function Send-Edge { param([int]$Message)
    $h = Get-EdgeWindow
    if ($h -eq [IntPtr]::Zero) { return $false }
    $r = Get-Rect $h
    $x = [int](($r.Right - $r.Left) / 2); $y = [int](($r.Bottom - $r.Top) / 2)
    [void][EdgeNative]::PostMessageW($h, $Message, [IntPtr]::Zero, [IntPtr](($y -shl 16) -bor $x))
    return $true
}
function Point-IsOnTheStrip { param([int]$X, [int]$Y)
    $p = New-Object EdgePoint; $p.X = $X; $p.Y = $Y
    $c = New-Object System.Text.StringBuilder 128
    [void][EdgeNative]::GetClassNameW([EdgeNative]::WindowFromPoint($p), $c, 128)
    return $c.ToString() -eq 'DayouDock.LayeredWindow'
}
# While the screen is locked, Windows lays a window of its lock screen over everything: the pointer reaches nothing.
function Screen-IsLocked {
    $p = New-Object EdgePoint; $p.X = 960; $p.Y = 540
    $c = New-Object System.Text.StringBuilder 128
    [void][EdgeNative]::GetClassNameW([EdgeNative]::WindowFromPoint($p), $c, 128)
    return $c.ToString() -eq 'LockScreenBackstopFrame'
}

$cursor = New-Object EdgePoint
Get-Process DayouDock -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Milliseconds 400
# Edge hiding with two pinned apps: the dock shows itself once at the start and then hides, which is when the strip appears.
'{"Version":1,"ShowMode":"AutoHide","IconSize":64,"Magnification":1.6,"ShowRunningApps":true,"FirstRunDone":true,"Pinned":[{"Target":"C:\\Windows\\explorer.exe","Name":"Explorer"},{"Target":"C:\\Windows\\System32\\notepad.exe","Name":"Notepad"}]}' | Set-Content -Encoding UTF8 $config

try {
    # Physical pixels for everything measured here, whatever the scaling of the screen.
    [void][EdgeNative]::SetThreadDpiAwarenessContext([IntPtr](-4))
    [void][EdgeNative]::GetCursorPos([ref]$cursor)
    $sw = [Diagnostics.Stopwatch]::StartNew()
    Start-Process -FilePath $exe
    $proc = $null
    while ($sw.ElapsedMilliseconds -lt 20000) {
        $proc = Get-Process DayouDock -ErrorAction SilentlyContinue | Select-Object -First 1
        if ($proc -and (Test-Path $log) -and (Select-String -Path $log -Pattern 'ready in' -Quiet)) { break }
        Start-Sleep -Milliseconds 50
    }
    "startup: $($sw.ElapsedMilliseconds) ms until the dock reported 'started'"
    $hidden = Wait-Log 'visibility -> hidden' 20000
    "the entrance is over and the dock is hidden: $hidden   (expected True)"
    Assert-UserStillAway 'startup'
    $locked = Screen-IsLocked
    "the screen is locked: $locked   (the steps with the real pointer are skipped then)"

    # 1. The strip is there, as long as the dock, at the bottom edge of the screen, felt by the pointer and not seen.
    $h = Get-EdgeWindow
    $r = Get-Rect $h
    $dock = Get-Rect ([EdgeNative]::FindWindowW('DayouDock.LayeredWindow', 'DayouDock'))
    $sc = [System.Windows.Forms.Screen]::PrimaryScreen.Bounds
    $wa = [System.Windows.Forms.Screen]::PrimaryScreen.WorkingArea
    $tb0 = Get-TaskbarRect
    $w = $r.Right - $r.Left; $ht = $r.Bottom - $r.Top
    $stripMid = [int](($r.Left + $r.Right) / 2); $dockMid = [int](($dock.Left + $dock.Right) / 2)
    $taskbarParks = $tb0.Top -ge ($sc.Bottom - 4)
    "strip found: $($h -ne [IntPtr]::Zero); window $($r.Left),$($r.Top) ${w}x${ht} px, visible $([EdgeNative]::IsWindowVisible($h)); its middle at x=$stripMid, the dock window's at x=$dockMid (the dock window is $($dock.Right - $dock.Left) px wide, the shadow included); its bottom edge $($sc.Bottom - $r.Bottom) px from the screen's bottom, the work area's bottom $($sc.Bottom - $wa.Bottom) px from it; the taskbar $($tb0.Top),$($tb0.Bottom)   (expected: found and visible; middles within 2 px; thickness 6 px at 150% and 8 at 200%; as long as the plate, so a little shorter than the dock window and 360 px at least; bottom edge flush with the screen's bottom when the taskbar hides itself, with the work area's bottom otherwise)"
    $px = $r.Left + 8; $py = $r.Top + [int]$ht / 2
    "the pointer reaches the strip at its left end: $(Point-IsOnTheStrip $px $py)   (expected True: a pixel with no opacity at all would let it through)"
    $pic = Get-EdgePicture 'edge-1-idle'
    "at rest: $pic   (expected visible True, pointer out, not waiting)"
    "   greatest opacity in its picture: $(Get-MaxOpacity "$out\edge-1-idle.png")   (expected 1)"
    Assert-UserStillAway 'strip'

    # 2. A touch as a message does nothing: Windows tells the strip at once that the pointer is not there, and the dwell is called off.
    $summons0 = Get-SummonsCount
    [void](Send-Edge 0x0200)
    Start-Sleep -Milliseconds 500
    "0.5 s after a touch (a message, the pointer elsewhere): $(Get-Visibility); summons: $((Get-SummonsCount) - $summons0)   (expected hidden; 0)"
    "   the strip: $(Get-EdgePicture 'edge-2-touched')   (expected not waiting)"
    # 3. A click as a message does nothing either: there is nothing to choose from the strip.
    [void](Send-Edge 0x0202)
    Start-Sleep -Milliseconds 500
    "0.5 s after a click (a message): $(Get-Visibility)   (expected hidden)"
    Assert-UserStillAway 'messages'

    # 4. The real pointer resting on the strip: the dock comes out within a moment, without a click; the strip stays and
    #    feels the pointer; the taskbar does not slide out; and the dock keeps out while the pointer rests there (past the
    #    2.5 s a "show the dock" from the tray would last).
    if (-not $locked) {
        $summons0 = Get-SummonsCount
        [void][EdgeNative]::SetCursorPos($stripMid, $r.Bottom - 2)
        $sw.Restart()
        $out2 = Wait-Log 'visibility -> shown' 3000
        $ms = $sw.ElapsedMilliseconds
        "pointer on the bottom edge under the dock: the dock came out: $out2, after $ms ms; summons: $((Get-SummonsCount) - $summons0)   (expected True within a few hundred ms; 1)"
        Start-Sleep -Milliseconds 500
        $tb1 = Get-TaskbarRect
        "   0.5 s with the pointer there: $(Get-Visibility); the taskbar $($tb1.Top),$($tb1.Bottom)   (expected shown; as before: parked)"
        "   the strip: $(Get-EdgePicture 'edge-4-out')   (expected visible True, pointer in)"
        $r2 = Get-Rect $h
        $dock2 = Get-Rect ([EdgeNative]::FindWindowW('DayouDock.LayeredWindow', 'DayouDock'))
        "   the strip with the dock out: $($r2.Left),$($r2.Top)-$($r2.Right),$($r2.Bottom), the dock window $($dock2.Left),$($dock2.Top)-$($dock2.Right),$($dock2.Bottom)   (expected: as long as before, but reaching up from the screen's bottom to 1 px above the dock window's bottom ($($dock2.Bottom - 1)), so that the pointer can walk up from the edge into the dock without a gap; thin again once the dock is in)"
        Start-Sleep -Milliseconds 3000
        "   4 s with the pointer still there: $(Get-Visibility)   (expected shown: the pointer rests on the strip)"
        Assert-UserStillAway 'resting'

        # 5. From the strip up into the dock: the dock stays out while the pointer is in it; back where it was: the dock goes in.
        [void][EdgeNative]::SetCursorPos($dockMid, [int](($dock.Top + $dock.Bottom) / 2))
        Start-Sleep -Milliseconds 3000
        "   3 s with the pointer inside the dock: $(Get-Visibility)   (expected shown)"
        [void][EdgeNative]::SetCursorPos($cursor.X, $cursor.Y)
        Start-Sleep -Milliseconds 1500
        "   1.5 s after the pointer left: $(Get-Visibility); the strip is visible: $([EdgeNative]::IsWindowVisible($h))   (expected hidden; True)"
        Assert-UserStillAway 'walk'

        # 5b. The strip is as long as the dock: the pointer on the bottom edge under the dock's left end (beyond what
        #     the middle half of the dock would cover) brings the dock out and not the taskbar. The edge just beyond
        #     the strip is the taskbar's: the dock stays in there (what the taskbar does there is Windows' own business,
        #     printed only).
        $summons0 = Get-SummonsCount
        $endX = $r.Left + 6
        [void][EdgeNative]::SetCursorPos($endX, $r.Bottom - 2)
        $sw.Restart()
        $out5 = Wait-Log 'visibility -> shown' 3000
        $tb5 = Get-TaskbarRect
        "pointer under the dock's left end (x=$endX, $($stripMid - $endX) px left of the strip's middle): the dock came out: $out5, after $($sw.ElapsedMilliseconds) ms; summons: $((Get-SummonsCount) - $summons0); the taskbar $($tb5.Top),$($tb5.Bottom)   (expected True within a few hundred ms; 1; as before: parked)"
        [void][EdgeNative]::SetCursorPos($cursor.X, $cursor.Y)
        Start-Sleep -Milliseconds 1500
        "   back, 1.5 s later: $(Get-Visibility)   (expected hidden)"
        $summons0 = Get-SummonsCount
        $beyond = $r.Left - 60
        [void][EdgeNative]::SetCursorPos($beyond, $sc.Bottom - 1)
        Start-Sleep -Milliseconds 800
        $tb6 = Get-TaskbarRect
        "pointer on the bottom edge 60 px beyond the strip's left end: $(Get-Visibility); summons: $((Get-SummonsCount) - $summons0); the taskbar $($tb6.Top),$($tb6.Bottom)   (expected hidden; 0; the taskbar's to wake: its top well above the screen's bottom, or still parked if Windows is slow about it)"
        [void][EdgeNative]::SetCursorPos($cursor.X, $cursor.Y)
        Start-Sleep -Milliseconds 1500
        Assert-UserStillAway 'ends'

        # 5c. The taskbar has been out once and parks again: Windows puts it on top each time it moves, and it would
        #     then lie over the strip's last rows, the rows a pointer at the very edge of the screen reaches. The
        #     strip must be above it again, and a swipe to the very last row under the dock must bring the dock out,
        #     not the taskbar (2026-12-22 morning: three swipes, three times the taskbar, never the dock).
        $sw.Restart()
        $parked = $false
        while ($sw.ElapsedMilliseconds -lt 6000) { $tb = Get-TaskbarRect; if ($tb.Top -ge ($sc.Bottom - 4)) { $parked = $true; break }; Start-Sleep -Milliseconds 200 }
        "the taskbar parked again: $parked (after $($sw.ElapsedMilliseconds) ms; its top at $($tb.Top), the screen's bottom $($sc.Bottom))   (expected True within a few seconds)"
        $above = $false; $z = [EdgeNative]::GetWindow(([EdgeNative]::FindWindowW('Shell_TrayWnd', $null)), 3); $i = 0
        while ($z -ne [IntPtr]::Zero -and $i -lt 60) { if ($z -eq $h) { $above = $true; break }; $z = [EdgeNative]::GetWindow($z, 3); $i++ }
        "the strip is above the parked taskbar: $above   (expected True)"
        $summons0 = Get-SummonsCount
        [void][EdgeNative]::SetCursorPos($stripMid, $sc.Bottom - 1)
        $sw.Restart()
        $out5c = Wait-Log 'visibility -> shown' 3000
        $tb5c = Get-TaskbarRect
        "pointer on the very last row of the screen under the dock: the dock came out: $out5c, after $($sw.ElapsedMilliseconds) ms; summons: $((Get-SummonsCount) - $summons0); the taskbar $($tb5c.Top),$($tb5c.Bottom)   (expected True within a few hundred ms; 1; the taskbar parked as before: its top at the screen's bottom minus 2)"
        [void][EdgeNative]::SetCursorPos($cursor.X, $cursor.Y)
        Start-Sleep -Milliseconds 1500
        "   back, 1.5 s later: $(Get-Visibility)   (expected hidden)"
        Assert-UserStillAway 'after the taskbar'

        # 9. The taskbar comes out on purpose, at the end of the edge: the strip steps aside while it is out, so
        #    that a pointer walking along the edge towards the taskbar never brings the dock out over it
        #    (2026-12-22: the user called the taskbar, the dock came out too and he could not click the taskbar);
        #    once the taskbar parks again the strip is back and above it, and the last row brings the dock out.
        $aside0 = @(Select-String -Path $log -Pattern 'taskbar -> out; .*strip aside').Count
        $armed0 = @(Select-String -Path $log -Pattern 'taskbar -> parked; .*strip armed').Count
        $summons0 = Get-SummonsCount
        [void][EdgeNative]::SetCursorPos($beyond, $sc.Bottom - 1)
        $sw.Restart(); $out9 = $false
        while ($sw.ElapsedMilliseconds -lt 4000) { $tb = Get-TaskbarRect; if ($tb.Top -lt ($sc.Bottom - 4)) { $out9 = $true; break }; Start-Sleep -Milliseconds 100 }
        Start-Sleep -Milliseconds 400
        $tb = Get-TaskbarRect
        "pointer at the end of the edge, the taskbar out: $out9 (after $($sw.ElapsedMilliseconds) ms; its top $($tb.Top), the screen's bottom $($sc.Bottom)); the strip visible $([EdgeNative]::IsWindowVisible($h)); $(Get-Visibility)   (expected True; its top well above the bottom; visible False: the strip stepped aside; hidden)"
        [void][EdgeNative]::SetCursorPos($stripMid, $sc.Bottom - 1)
        Start-Sleep -Milliseconds 700
        "   the pointer walks along the edge to the taskbar under the dock, 0.7 s later: $(Get-Visibility); summons: $((Get-SummonsCount) - $summons0); the taskbar $($tb.Top),$($tb.Bottom) now $((Get-TaskbarRect).Top)   (expected hidden; 0: the dock leaves the taskbar to the user while it is out)"
        [void][EdgeNative]::SetCursorPos($cursor.X, $cursor.Y)
        $sw.Restart(); $parked9 = $false
        while ($sw.ElapsedMilliseconds -lt 6000) { $tb = Get-TaskbarRect; if ($tb.Top -ge ($sc.Bottom - 4)) { $parked9 = $true; break }; Start-Sleep -Milliseconds 200 }
        Start-Sleep -Milliseconds 300
        $aside = @(Select-String -Path $log -Pattern 'taskbar -> out; .*strip aside').Count - $aside0
        $armed = @(Select-String -Path $log -Pattern 'taskbar -> parked; .*strip armed').Count - $armed0
        "the taskbar parked again: $parked9; the strip back and visible $([EdgeNative]::IsWindowVisible($h)); log lines since: aside $aside, armed $armed   (expected True; True; 1 and 1)"
        $above9 = $false; $z = [EdgeNative]::GetWindow(([EdgeNative]::FindWindowW('Shell_TrayWnd', $null)), 3); $i = 0
        while ($z -ne [IntPtr]::Zero -and $i -lt 60) { if ($z -eq $h) { $above9 = $true; break }; $z = [EdgeNative]::GetWindow($z, 3); $i++ }
        "   the strip is above the parked taskbar: $above9   (expected True)"
        $summons0 = Get-SummonsCount
        [void][EdgeNative]::SetCursorPos($stripMid, $sc.Bottom - 1)
        $sw.Restart()
        $out9c = Wait-Log 'visibility -> shown' 3000
        "pointer on the very last row under the dock once more: the dock came out: $out9c, after $($sw.ElapsedMilliseconds) ms; summons: $((Get-SummonsCount) - $summons0)   (expected True within a few hundred ms; 1)"
        [void][EdgeNative]::SetCursorPos($cursor.X, $cursor.Y)
        Start-Sleep -Milliseconds 1500
        "   back, 1.5 s later: $(Get-Visibility)   (expected hidden)"
        Assert-UserStillAway 'the taskbar called on purpose'
    }

    # 6. A pass along the edge: the pointer in the strip and gone before the dwell is over brings nothing out.
    if (-not $locked) {
        $summons0 = Get-SummonsCount
        [void][EdgeNative]::SetCursorPos($stripMid, $r.Bottom - 2)
        Start-Sleep -Milliseconds 40
        [void][EdgeNative]::SetCursorPos($cursor.X, $cursor.Y)
        Start-Sleep -Milliseconds 800
        "a 40 ms pass over the strip, 0.8 s later: $(Get-Visibility); summons: $((Get-SummonsCount) - $summons0)   (expected hidden; 0)"
        Assert-UserStillAway 'pass'
    }

    # 7. Idle cost with the strip armed and nothing showing: nothing may wake the process.
    $proc.Refresh(); $cpu0 = $proc.TotalProcessorTime
    Start-Sleep -Seconds 10
    $proc.Refresh(); $cpu1 = $proc.TotalProcessorTime
    "idle 10 s, dock hidden and the strip armed: cpu delta = $([math]::Round(($cpu1 - $cpu0).TotalMilliseconds)) ms, private = $([math]::Round($proc.PrivateMemorySize64 / 1MB, 1)) MB   (expected cpu delta under 100 ms)"
    Assert-UserStillAway 'idle'

    # 8. Smart hiding (the user's mode): the strip is up with the dock out on its own as well, as the shield over the
    #    taskbar's seam (2026-12-22: the user swiped down under the dock on his own desktop and got the taskbar).
    Stop-Process -Id $proc.Id -Force
    Start-Sleep -Milliseconds 400
    '{"Version":1,"ShowMode":"SmartHide","IconSize":64,"Magnification":1.6,"ShowRunningApps":true,"FirstRunDone":true,"Pinned":[{"Target":"C:\\Windows\\explorer.exe","Name":"Explorer"},{"Target":"C:\\Windows\\System32\\notepad.exe","Name":"Notepad"}]}' | Set-Content -Encoding UTF8 $config
    $sw.Restart()
    Start-Process -FilePath $exe
    $ready8 = Wait-Log 'ready in' 20000
    $proc = Get-Process DayouDock -ErrorAction SilentlyContinue | Select-Object -First 1
    Start-Sleep -Milliseconds 2500
    $h8 = Get-EdgeWindow
    "smart hiding: started $ready8 after $($sw.ElapsedMilliseconds) ms; $(Get-Visibility); the strip found $($h8 -ne [IntPtr]::Zero), visible $([EdgeNative]::IsWindowVisible($h8))   (expected True; shown or hidden, as windows stand; found and visible True: the dock's stretch of the edge is the dock's whether it is in or out)"
    "   the bottom edge under the dock reaches the strip: $(Point-IsOnTheStrip $stripMid ($sc.Bottom - 1))   (expected True: the seam the parked taskbar leaves is covered)"
    "   the taskbar $($tb0.Top),$($tb0.Bottom) at the start, $(Get-TaskbarRect | ForEach-Object { $_.Top }) now   (expected parked as before)"
    if (-not $locked) {
        # 8b. On the dock's own desktop the user calls the taskbar at the end of the edge: the strip steps aside, the
        #     dock stays out (nothing covers the desktop), and the edge under the dock is the taskbar's until it parks.
        $r8 = Get-Rect $h8; $stripMid8 = [int](($r8.Left + $r8.Right) / 2); $beyond8 = $r8.Left - 60
        $summons0 = Get-SummonsCount
        [void][EdgeNative]::SetCursorPos($beyond8, $sc.Bottom - 1)
        $sw.Restart(); $out8 = $false
        while ($sw.ElapsedMilliseconds -lt 4000) { $tb = Get-TaskbarRect; if ($tb.Top -lt ($sc.Bottom - 4)) { $out8 = $true; break }; Start-Sleep -Milliseconds 100 }
        Start-Sleep -Milliseconds 400
        "on the dock's desktop, pointer at the end of the edge, the taskbar out: $out8 (after $($sw.ElapsedMilliseconds) ms; its top $($tb.Top)); the strip visible $([EdgeNative]::IsWindowVisible($h8)); $(Get-Visibility)   (expected True; well above the bottom; visible False: aside; shown still: the desktop is in front)"
        [void][EdgeNative]::SetCursorPos($stripMid8, $sc.Bottom - 1)
        Start-Sleep -Milliseconds 700
        "   the pointer walks along the edge to under the dock, 0.7 s later: $(Get-Visibility); summons: $((Get-SummonsCount) - $summons0)   (expected shown as before; 0)"
        [void][EdgeNative]::SetCursorPos($cursor.X, $cursor.Y)
        $sw.Restart(); $parked8 = $false
        while ($sw.ElapsedMilliseconds -lt 6000) { $tb = Get-TaskbarRect; if ($tb.Top -ge ($sc.Bottom - 4)) { $parked8 = $true; break }; Start-Sleep -Milliseconds 200 }
        Start-Sleep -Milliseconds 300
        "the taskbar parked again: $parked8; the strip back and visible $([EdgeNative]::IsWindowVisible($h8))   (expected True; True)"
        Assert-UserStillAway 'the taskbar called on the desktop'
    }
    if (-not $locked) {
        # 9. A background application flashes its button and brings the taskbar out (2026-12-22: Teams and WeChat did it,
        #    and the taskbar stayed out until the user switched to the application). After a grace period the dock stops
        #    the flashing and hides and shows the windows for a moment, and the taskbar goes back by itself.
        [void][EdgeNative]::SetCursorPos([int](($sc.Left + $sc.Right) / 2), [int](($sc.Top + $sc.Bottom) / 2))
        $flash = [EdgeNative]::MakeFlashing()   # its own thread pumps for 2.5 s, then flashes
        $sw.Restart(); $out9 = $false
        while ($sw.ElapsedMilliseconds -lt 8000) { $tb = Get-TaskbarRect; if ($tb.Top -lt ($sc.Bottom - 4)) { $out9 = $true; break }; Start-Sleep -Milliseconds 100 }
        "a flashing button brings the taskbar out: $out9 (after $($sw.ElapsedMilliseconds) ms, 2.5 s of them before the flash; its top $($tb.Top))   (expected True)"
        $sw.Restart(); $parked9 = $false
        while ($sw.ElapsedMilliseconds -lt 9000) { $tb = Get-TaskbarRect; if ($out9 -and $tb.Top -ge ($sc.Bottom - 4)) { $parked9 = $true; break }; Start-Sleep -Milliseconds 200 }
        Start-Sleep -Milliseconds 600
        "   the dock sends it back: $parked9 (after $($sw.ElapsedMilliseconds) ms; its top $(Get-TaskbarRect | ForEach-Object { $_.Top }))   (expected True, 3 to 6 s)"
        $episode = Select-String -Path $log -Pattern '(\d+) window\(s\) flashed: (.*); hid (\d+)' | Select-Object -Last 1
        $flashedN = 0; $hidN = 0; $names = ''
        if ($episode -and $episode.Line -match '(\d+) window\(s\) flashed: (.*); hid (\d+)') { $flashedN = [int]$Matches[1]; $names = $Matches[2]; $hidN = [int]$Matches[3] }
        "   the log: $flashedN window(s) flashed ($names), hid $hidN, $shown x 'showed ... again'   (expected 1 (\u201cedge test flash\u201d), 1 and 1)"
        if ($flash -ne [IntPtr]::Zero) {
            "   the flashing window afterwards: visible $([EdgeNative]::IsWindowVisible($flash)), still minimized $([EdgeNative]::IsIconic($flash))   (expected True and True)"
            [EdgeNative]::StopFlashing()   # its own thread destroys it
        }
        [void][EdgeNative]::SetCursorPos($cursor.X, $cursor.Y)
        Assert-UserStillAway 'a flashing button'
    }
    if (-not $locked) {
        # 10. The Start menu opens (the Win key): the taskbar comes out with it and nothing flashed. The dock leaves
        #     every window alone (until 2026-12-23 it hid them all after the grace period: the window in front, the
        #     Start menu, was not one of ours, so nothing was spared).
        [void][EdgeNative]::SetCursorPos([int](($sc.Left + $sc.Right) / 2), [int](($sc.Top + $sc.Bottom) / 2))
        $hid0 = @(Select-String -Path $log -Pattern '; hid \d+').Count
        $left0 = @(Select-String -Path $log -Pattern 'no button flashed since it came out, leaving it').Count
        [EdgeNative]::Tap(0x5B)   # VK_LWIN
        $sw.Restart(); $out10 = $false
        while ($sw.ElapsedMilliseconds -lt 4000) { $tb = Get-TaskbarRect; if ($tb.Top -lt ($sc.Bottom - 4)) { $out10 = $true; break }; Start-Sleep -Milliseconds 100 }
        "the Start menu brings the taskbar out: $out10 (after $($sw.ElapsedMilliseconds) ms; its top $($tb.Top))   (expected True)"
        Start-Sleep -Milliseconds 4500
        $tb = Get-TaskbarRect
        $hid10 = @(Select-String -Path $log -Pattern '; hid \d+').Count - $hid0
        $left10 = @(Select-String -Path $log -Pattern 'no button flashed since it came out, leaving it').Count - $left0
        "   4.5 s later: the taskbar still out $($tb.Top -lt ($sc.Bottom - 4)); the dock hid $hid10 windows; $left10 x 'no button flashed ... leaving it'   (expected True; 0; 1)"
        [EdgeNative]::Tap(0x1B)   # Esc closes the Start menu
        $sw.Restart(); $parked10 = $false
        while ($sw.ElapsedMilliseconds -lt 6000) { $tb = Get-TaskbarRect; if ($tb.Top -ge ($sc.Bottom - 4)) { $parked10 = $true; break }; Start-Sleep -Milliseconds 200 }
        "   Esc: the taskbar parked again: $parked10   (expected True)"
        [void][EdgeNative]::SetCursorPos($cursor.X, $cursor.Y)
        Assert-UserStillAway 'the Start menu'
    }
    "--- the dock's log: edge strip, visibility, taskbar, flashing, warnings ---"
    Select-String -Path $log -Pattern 'edge strip:|visibility|taskbar ->|flashed|showed|WARN|ERROR' | ForEach-Object { $_.Line }
}
finally {
    [void][EdgeNative]::SetCursorPos($cursor.X, $cursor.Y)
    Restore-UserDock
}
