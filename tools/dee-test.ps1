# The dee button: while the dock is hidden (edge hiding, or hidden behind a window) a red d sits in the corner of the
# screen; a touch brings the dock out, a click keeps it out longer, the pointer can walk in from the corner, and the
# button costs nothing while idle. Messages only, so it works while the screen is locked. The dock runs with a
# configuration of the test's own (see test-config.ps1); the user's is never touched.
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
public static class DeeNative {
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr FindWindowW(string className, string title);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out DeeRect r);
    [DllImport("user32.dll")] public static extern bool PostMessageW(IntPtr h, int msg, IntPtr w, IntPtr l);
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
# A touch is a WM_MOUSEMOVE at the centre of the button; a click adds the button down and up.
function Touch-Dee { param([switch]$Click)
    $h = [DeeNative]::FindWindowW('DayouDock.LayeredWindow', 'DayouDock.Dee')
    if ($h -eq [IntPtr]::Zero) { return $false }
    $r = New-Object DeeRect
    [void][DeeNative]::GetWindowRect($h, [ref]$r)
    $x = [int](($r.Right - $r.Left) / 2); $y = [int](($r.Bottom - $r.Top) / 2)
    $lp = [IntPtr](($y -shl 16) -bor $x)
    [void][DeeNative]::PostMessageW($h, 0x0200, [IntPtr]::Zero, $lp)
    if ($Click) {
        [void][DeeNative]::PostMessageW($h, 0x0201, [IntPtr]1, $lp)
        [void][DeeNative]::PostMessageW($h, 0x0202, [IntPtr]::Zero, $lp)
    }
    return $true
}

Get-Process DayouDock -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Milliseconds 400
# Edge hiding with two pinned apps: the dock shows itself once at the start and then hides, which is when the button appears.
'{"Version":1,"ShowMode":"AutoHide","IconSize":64,"Magnification":1.6,"ShowRunningApps":true,"FirstRunDone":true,"Pinned":[{"Target":"C:\\Windows\\explorer.exe","Name":"Explorer"},{"Target":"C:\\Windows\\System32\\notepad.exe","Name":"Notepad"}]}' | Set-Content -Encoding UTF8 $config

try {
    # Physical pixels for everything measured here, whatever the scaling of the screen.
    [void][DeeNative]::SetThreadDpiAwarenessContext([IntPtr](-4))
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

    # 1. The button is there, in the corner of the screen.
    $h = [DeeNative]::FindWindowW('DayouDock.LayeredWindow', 'DayouDock.Dee')
    $r = New-Object DeeRect
    if ($h -ne [IntPtr]::Zero) { [void][DeeNative]::GetWindowRect($h, [ref]$r) }
    $b = [System.Windows.Forms.Screen]::PrimaryScreen.Bounds
    $w = $r.Right - $r.Left; $ht = $r.Bottom - $r.Top
    "button found: $($h -ne [IntPtr]::Zero); window $($r.Left),$($r.Top) ${w}x${ht} on a $($b.Width)x$($b.Height) screen; gap to the right edge $($b.Width - $r.Right) px, to the bottom $($b.Height - $r.Bottom) px   (expected: found; the window is 60 DIP = 90 px at 150% with the 40 DIP disc in the middle, its gap to the right edge 6 DIP = 9 px, the same plus the hidden taskbar's strip at the bottom)"
    Assert-UserStillAway 'button'

    # 2. A touch brings the dock out; it goes back about 1.5 s later when the pointer does not come in.
    [void](Touch-Dee)
    Start-Sleep -Milliseconds 500
    "0.5 s after a touch: $(Get-Visibility)   (expected shown)"
    [void](Invoke-Dock @('--snapshot', "$out\dee-1-shown"))
    Start-Sleep -Milliseconds 2300
    "2.8 s after the touch: $(Get-Visibility)   (expected hidden)"
    Assert-UserStillAway 'touch'

    # 3. A click keeps it out longer: 2.5 s.
    [void](Touch-Dee -Click)
    Start-Sleep -Milliseconds 1900
    "1.9 s after a click: $(Get-Visibility)   (expected shown)"
    Start-Sleep -Milliseconds 1900
    "3.8 s after a click: $(Get-Visibility)   (expected hidden)"

    # 4. The pointer walks in from the corner: the dock stays out while the pointer is in it, and goes back once it leaves.
    [void](Touch-Dee)
    Start-Sleep -Milliseconds 300
    [void](Invoke-Dock @('--poke', 'move:200,100'))
    Start-Sleep -Milliseconds 2200
    "2.5 s after the touch, pointer inside the dock: $(Get-Visibility)   (expected shown)"
    [void](Invoke-Dock @('--poke', 'leave'))
    Start-Sleep -Milliseconds 1500
    "1.5 s after the pointer left: $(Get-Visibility)   (expected hidden)"

    # 5. Idle cost with the button showing: nothing may wake the process.
    $proc.Refresh(); $cpu0 = $proc.TotalProcessorTime
    Start-Sleep -Seconds 10
    $proc.Refresh(); $cpu1 = $proc.TotalProcessorTime
    "idle 10 s, dock hidden and the button showing: cpu delta = $([math]::Round(($cpu1 - $cpu0).TotalMilliseconds)) ms, private = $([math]::Round($proc.PrivateMemorySize64 / 1MB, 1)) MB   (expected cpu delta under 100 ms)"
    "--- the dock's log: dee, visibility, warnings ---"
    Select-String -Path $log -Pattern 'dee|visibility|WARN|ERROR' | ForEach-Object { $_.Line }
}
finally {
    Restore-UserDock
}
