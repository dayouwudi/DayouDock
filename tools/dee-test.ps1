# The corner: while the dock is hidden by edge hiding, a patch of 96 DIP in the corner of the screen feels the pointer
# (and runs on past the work area to the screen's edge and corner, over the strip where the taskbar parks), although
# nothing is to be seen there; the red d shows only while the pointer is in the patch, a click brings the dock
# out and keeps it out 2.5 s, the pointer can walk in from the corner, and the patch costs nothing while idle. A touch
# no longer brings the dock out. Clicks and touches are messages, so they work while the screen is locked; seeing the d
# needs the real pointer, so those steps move it with SetCursorPos (which is not input: the check that the user is away
# is not disturbed) and are skipped while the screen is locked. The dock runs with a configuration of the test's own
# (see test-config.ps1); the user's is never touched.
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
public struct DeeRect { public int Left, Top, Right, Bottom; }
public struct DeePoint { public int X, Y; }
public static class DeeNative {
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr FindWindowW(string className, string title);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out DeeRect r);
    [DllImport("user32.dll")] public static extern bool PostMessageW(IntPtr h, int msg, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] public static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] public static extern bool GetCursorPos(out DeePoint p);
    [DllImport("user32.dll")] public static extern IntPtr WindowFromPoint(DeePoint p);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetClassNameW(IntPtr h, System.Text.StringBuilder name, int size);
    [DllImport("user32.dll")] public static extern IntPtr SetThreadDpiAwarenessContext(IntPtr ctx);
}
'@
Add-Type -AssemblyName System.Windows.Forms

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
function Get-DeeWindow { [DeeNative]::FindWindowW('DayouDock.LayeredWindow', 'DayouDock.Dee') }
function Get-Rect($h) { $r = New-Object DeeRect; if ($h -ne [IntPtr]::Zero) { [void][DeeNative]::GetWindowRect($h, [ref]$r) }; return $r }
# What the corner shows now, as the dock itself reports it when asked for a picture: "(dee shown, step N of 3 ...)" or "(dee not shown ...)".
function Get-DeePicture { param([string]$Name)
    [void](Invoke-Dock @('--dsnapshot', "$out\$Name"))
    $line = (Select-String -Path $log -Pattern 'dee button: picture saved' | Select-Object -Last 1).Line
    $i = $line.IndexOf('(dee'); if ($i -lt 0) { return 'no picture' }
    return $line.Substring($i)
}
# A touch is a WM_MOUSEMOVE at the centre of the patch, a click the button up there: messages, so they also work while the screen is locked.
function Send-Dee { param([int]$Message)
    $h = Get-DeeWindow
    if ($h -eq [IntPtr]::Zero) { return $false }
    $r = Get-Rect $h
    $x = [int](($r.Right - $r.Left) / 2); $y = [int](($r.Bottom - $r.Top) / 2)
    [void][DeeNative]::PostMessageW($h, $Message, [IntPtr]::Zero, [IntPtr](($y -shl 16) -bor $x))
    return $true
}
# While the screen is locked, Windows lays a window of its lock screen over everything: the pointer reaches nothing.
function Screen-IsLocked {
    $p = New-Object DeePoint; $p.X = 960; $p.Y = 540
    $c = New-Object System.Text.StringBuilder 128
    [void][DeeNative]::GetClassNameW([DeeNative]::WindowFromPoint($p), $c, 128)
    return $c.ToString() -eq 'LockScreenBackstopFrame'
}

$cursor = New-Object DeePoint
Get-Process DayouDock -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Milliseconds 400
# Edge hiding with two pinned apps: the dock shows itself once at the start and then hides, which is when the patch appears.
'{"Version":1,"ShowMode":"AutoHide","IconSize":64,"Magnification":1.6,"ShowRunningApps":true,"FirstRunDone":true,"Pinned":[{"Target":"C:\\Windows\\explorer.exe","Name":"Explorer"},{"Target":"C:\\Windows\\System32\\notepad.exe","Name":"Notepad"}]}' | Set-Content -Encoding UTF8 $config

try {
    # Physical pixels for everything measured here, whatever the scaling of the screen.
    [void][DeeNative]::SetThreadDpiAwarenessContext([IntPtr](-4))
    [void][DeeNative]::GetCursorPos([ref]$cursor)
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

    # 1. The patch is there, in the corner of the screen, and nothing is to be seen in it.
    $h = Get-DeeWindow
    $r = Get-Rect $h
    $wa = [System.Windows.Forms.Screen]::PrimaryScreen.WorkingArea
    $w = $r.Right - $r.Left; $ht = $r.Bottom - $r.Top
    "patch found: $($h -ne [IntPtr]::Zero); window $($r.Left),$($r.Top) ${w}x${ht} px, its right edge $($wa.Right - $r.Right) px from the work area's right and its bottom $($wa.Bottom - $r.Bottom) px from the work area's bottom; work area $($wa.Width)x$($wa.Height)   (expected: found; 96 DIP square at the work area's corner and on down to the screen's bottom, the strip of the hidden taskbar included: 192x288 px at 200% and 144x216 at 150%; flush with the right edge; its bottom as far below the work area as the screen is)"
    $sc = [System.Windows.Forms.Screen]::PrimaryScreen.Bounds
    $tb = [DeeNative]::FindWindowW('Shell_TrayWnd', $null)
    $tb0 = Get-Rect $tb
    "   the screen is $($sc.Width)x$($sc.Height); the taskbar $($tb0.Left),$($tb0.Top) $($tb0.Right - $tb0.Left)x$($tb0.Bottom - $tb0.Top)   (expected: the patch's bottom edge at the screen's bottom $($sc.Bottom); the taskbar parked at the screen's bottom)"
    "at rest: $(Get-DeePicture 'dee-1-idle')   (expected not shown)"
    Assert-UserStillAway 'patch'

    # 2. A touch no longer brings the dock out, and with the pointer not really in the patch the d does not stay either:
    #    the patch asks Windows to tell it when the pointer leaves, and Windows answers at once, because it is not there.
    [void](Send-Dee 0x0200)
    Start-Sleep -Milliseconds 500
    "0.5 s after a touch (a message, the pointer elsewhere): $(Get-Visibility)   (expected hidden)"
    "   the corner: $(Get-DeePicture 'dee-2-touched')   (expected not shown)"
    Assert-UserStillAway 'touch'

    # 3. The real pointer in the corner, in its far corner: the d shows within a moment, and the dock stays hidden.
    if (-not $locked) {
        [void][DeeNative]::SetCursorPos($r.Left + 8, $r.Top + 8)
        Start-Sleep -Milliseconds 400
        "pointer in the patch, 0.4 s: $(Get-DeePicture 'dee-3-shown')   (expected shown, step 3 of 3)"
        "   dock: $(Get-Visibility)   (expected hidden)"
        [void][DeeNative]::SetCursorPos($cursor.X, $cursor.Y)
        Start-Sleep -Milliseconds 400
        "pointer back where it was, 0.4 s: $(Get-DeePicture 'dee-3-gone')   (expected not shown)"
        Assert-UserStillAway 'pointer'
    }

    # 3b. The pointer thrown into the very corner of the screen, the strip where the taskbar parks: the patch reaches
    #     there too, so the d shows, the dock stays hidden and the taskbar does not slide out.
    if (-not $locked) {
        [void][DeeNative]::SetCursorPos($sc.Right - 1, $sc.Bottom - 1)
        Start-Sleep -Milliseconds 400
        "pointer in the very corner of the screen, 0.4 s: $(Get-DeePicture 'dee-3b-corner')   (expected shown, step 3 of 3)"
        $tb1 = Get-Rect $tb
        "   the taskbar: $($tb1.Left),$($tb1.Top) $($tb1.Right - $tb1.Left)x$($tb1.Bottom - $tb1.Top)   (expected as before, parked)"
        "   dock: $(Get-Visibility)   (expected hidden)"
        [void][DeeNative]::SetCursorPos($cursor.X, $cursor.Y)
        Start-Sleep -Milliseconds 400
        "pointer back where it was, 0.4 s: $(Get-DeePicture 'dee-3b-gone')   (expected not shown)"
        Assert-UserStillAway 'corner'
    }

    # 4. A click brings the dock out and keeps it out 2.5 s; the patch is not there while the dock is out.
    [void](Send-Dee 0x0202)
    Start-Sleep -Milliseconds 600
    "0.6 s after a click: $(Get-Visibility); the patch is visible: $([DeeNative]::IsWindowVisible($h))   (expected shown; False)"
    Start-Sleep -Milliseconds 1300
    "1.9 s after a click: $(Get-Visibility)   (expected shown)"
    Start-Sleep -Milliseconds 1900
    "3.8 s after a click: $(Get-Visibility); the patch is visible: $([DeeNative]::IsWindowVisible($h))   (expected hidden; True)"
    Assert-UserStillAway 'click'

    # 5. The pointer walks in from the corner, onto the d at the work area's corner: a click, then the pointer goes up
    #    into the dock; the dock stays out while the pointer is in it and goes back once it leaves.
    if (-not $locked) {
        [void][DeeNative]::SetCursorPos($r.Right - 8, $r.Top + 8)
        Start-Sleep -Milliseconds 300
        [void](Send-Dee 0x0202)
        Start-Sleep -Milliseconds 600
        $d = Get-Rect ([DeeNative]::FindWindowW('DayouDock.LayeredWindow', 'DayouDock'))
        [void][DeeNative]::SetCursorPos([int](($d.Left + $d.Right) / 2), [int](($d.Top + $d.Bottom) / 2))
        Start-Sleep -Milliseconds 3000
        "3.9 s after the click, pointer inside the dock: $(Get-Visibility)   (expected shown)"
        [void][DeeNative]::SetCursorPos($cursor.X, $cursor.Y)
        Start-Sleep -Milliseconds 1500
        "1.5 s after the pointer left: $(Get-Visibility)   (expected hidden)"
        Assert-UserStillAway 'walk'
    }

    # 6. Idle cost with the patch armed and nothing showing: nothing may wake the process.
    $proc.Refresh(); $cpu0 = $proc.TotalProcessorTime
    Start-Sleep -Seconds 10
    $proc.Refresh(); $cpu1 = $proc.TotalProcessorTime
    "idle 10 s, dock hidden and the patch armed: cpu delta = $([math]::Round(($cpu1 - $cpu0).TotalMilliseconds)) ms, private = $([math]::Round($proc.PrivateMemorySize64 / 1MB, 1)) MB   (expected cpu delta under 100 ms)"
    "--- the dock's log: dee, visibility, warnings ---"
    Select-String -Path $log -Pattern 'dee button: the|visibility|WARN|ERROR' | ForEach-Object { $_.Line }
}
finally {
    [void][DeeNative]::SetCursorPos($cursor.X, $cursor.Y)
    Restore-UserDock
}
