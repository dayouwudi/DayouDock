# Test for windows that belong to a pinned item although they are not what it launches: a launcher (a batch file
# of the test's own) starts Character Map; the dock must put that window under the launcher's icon, remember the tie
# in its configuration, switch to that window on a click instead of starting another copy, and forget the tie again
# when asked. Runs on the published build with a configuration of the test's own; the Character Map the test starts
# is closed again. Clicks are messages, nothing touches the pointer.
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

Add-Type -TypeDefinition @'
using System; using System.Runtime.InteropServices;
public static class TieTestNative {
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr FindWindowW(string cls, string title);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT rect);
    [DllImport("user32.dll")] public static extern IntPtr SetThreadDpiAwarenessContext(IntPtr context);
    [StructLayout(LayoutKind.Sequential)] public struct RECT { public int Left, Top, Right, Bottom; }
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
function Get-Pinned { param([string]$Path) return @((Get-Content $Path -Raw | ConvertFrom-Json).Pinned) }
function Launcher { return @(Get-Pinned $config | Where-Object { $_.Target -like '*.bat' })[0] }
function Ties { return @((Launcher).AlsoKnownAs | Where-Object { $_ }) }
function MapCount { return @(Get-Process charmap -ErrorAction SilentlyContinue).Count }
function Close-NewMaps($before) {
    $fresh = @(Get-Process charmap -ErrorAction SilentlyContinue | Where-Object { $before -notcontains $_.Id })
    foreach ($p in $fresh) { [void]$p.CloseMainWindow() }
    if ($fresh.Count -gt 0) { Start-Sleep -Milliseconds 1200 }
    foreach ($p in $fresh) { if (-not $p.HasExited) { $p.Kill() } }
    Start-Sleep -Milliseconds 600
    "character map(s) started by the test: $($fresh.Count), closed again"
}
# Geometry in dip from the dock's own numbers (shadow margin 20, plate side pad 22, icons 64 with gaps of 11),
# scaled by what the dock logged for this screen. The icon row's centre sits 62 dip above the window's bottom edge
# (shadow 20 + plate pad 10 + half an icon 32; the tooltip room above the plate does not move it).
$scale = 1.0
function Px($dip) { [int][Math]::Round($dip * $scale) }
function Icon-Point($index) {
    $r = New-Object TieTestNative+RECT
    if (-not [TieTestNative]::GetWindowRect([TieTestNative]::FindWindowW('DayouDock.LayeredWindow', 'DayouDock'), [ref]$r)) { return @{ X = 0; Y = 0 } }
    return @{ X = (Px 20) + (Px 22) + $index * ((Px 64) + (Px 11)) + [int]((Px 64) / 2); Y = ($r.Bottom - $r.Top) - (Px 62) }
}

try {
    # Explorer and the launcher on the dock; running apps shown, so a Character Map that is not recognised would appear at the end.
    $bat = Join-Path $testDir 'launch-charmap.bat'
    Set-Content -Path $bat -Value "@echo off`r`n`"%SystemRoot%\System32\charmap.exe`"`r`n" -Encoding ASCII
    $batJson = $bat.Replace('\', '\\')
    '{"Version":1,"Edge":"Bottom","ShowMode":"Always","IconSize":64,"Magnification":1.0,"ShowRunningApps":true,"FirstRunDone":true,"Pinned":[' +
        '{"Target":"C:\\WINDOWS\\explorer.exe","Name":"Explorer"},' +
        ('{{"Target":"{0}","Name":"Launcher"}}' -f $batJson) + ']}' | Set-Content -Encoding UTF8 $config
    Start-Dock
    $m = Select-String -Path $log -Pattern ' dpi ([0-9.]+),' | Select-Object -First 1
    if ($m) { $scale = [double]$m.Matches[0].Groups[1].Value }
    "scale from the log: $scale"
    # Without this a non-dpi-aware test process gets logical pixels from GetWindowRect and aims its clicks above the icons.
    [void][TieTestNative]::SetThreadDpiAwarenessContext([IntPtr](-4))
    $before = @(Get-Process charmap -ErrorAction SilentlyContinue | ForEach-Object { $_.Id })

    # 1. A click on the launcher runs the batch file through cmd.exe; the window it starts must end up under the launcher's icon.
    $pt = Icon-Point 1
    Invoke-Dock @('--poke', "move:$($pt.X),$($pt.Y)", "down:$($pt.X),$($pt.Y)", "up:$($pt.X),$($pt.Y)")
    $sw = [Diagnostics.Stopwatch]::StartNew()
    while ($sw.ElapsedMilliseconds -lt 15000 -and (MapCount) -eq $before.Count) { Start-Sleep -Milliseconds 100 }
    Start-Sleep -Milliseconds 2500
    "character map running after the click: $((MapCount) -gt $before.Count)   (expected True)"
    [void](Invoke-Dock @('--snapshot', "$out\t1-launched"))
    "learned: $((Ties) -join ', ')   (expected: the path of charmap.exe, plus the terminal hosting the batch where one is the default terminal)"
    "log says: $((Select-String -Path $log -Pattern 'belong to' | Select-Object -First 1 | ForEach-Object { $_.Line.Substring(0, [Math]::Min(150, $_.Line.Length)) }))"
    "no launch failed line: $(-not (Select-String -Path $log -Pattern 'launch failed' -Quiet))   (expected True)"

    # 2. Another click must switch to that window, not start a second copy.
    $count = MapCount
    Invoke-Dock @('--poke', 'leave', 'wait:800', "move:$($pt.X),$($pt.Y)", "down:$($pt.X),$($pt.Y)", "up:$($pt.X),$($pt.Y)", 'wait:2500')
    "count after a second click: $(MapCount) (was $count)   (expected: the same)"
    [void](Invoke-Dock @('--snapshot', "$out\t2-activated"))

    # 3. The menu of the launcher: its last line forgets the tie; the window then stands among the running apps and
    #    a click on the launcher starts a second copy. Lines: switch to, open a new window, close window, [switch to
    #    window... when the launcher has more than one window: where Windows Terminal is the default terminal its window
    #    hosting the batch counts too], separator, remove, move to "more apps", forget. A menu opened by the right mouse
    #    button starts with no highlighted line and only takes DOWN keys from a posted message (END, UP from nothing:
    #    ignored), so the count of down keys follows the lines: 6, or 7 when a second program was tied as well.
    $downs = 6
    if (@(Ties).Count -gt 1) { $downs = 7 }
    $keys = @('wait:700')
    for ($i = 0; $i -lt $downs; $i++) { $keys += 'key:0x28'; $keys += 'wait:120' }
    Invoke-Dock (@('--poke', "rclick:$($pt.X),$($pt.Y)") + $keys + @('key:0x0D', 'wait:1200'))
    "menu: $downs down keys to the last line"
    $launcherGroup = (Get-Content $config -Raw | ConvertFrom-Json).Pinned | Where-Object { $_.Target -like '*launch-charmap.bat' } | ForEach-Object { [string]$_.Group }
    "launcher still on the dock after the menu: $(([string]::IsNullOrEmpty($launcherGroup)) -or ($launcherGroup -eq 'Dock'))   (expected True; the empty group of a fresh config and 'Dock' mean the same)"
    "ties after the menu's last line: $((Ties).Count)   (expected 0)"
    [void](Invoke-Dock @('--snapshot', "$out\t3-forgotten"))
    $count = MapCount
    Invoke-Dock @('--poke', 'leave', 'wait:800', "move:$($pt.X),$($pt.Y)", "down:$($pt.X),$($pt.Y)", "up:$($pt.X),$($pt.Y)", 'wait:2500')
    "count after a click once the tie is gone: $(MapCount) (was $count)   (expected: one more: the launcher ran again)"
    Close-NewMaps $before

    "--- dock log (last 30 lines) ---"
    Get-Content $log -Tail 30 | ForEach-Object { $_.Substring(0, [Math]::Min(170, $_.Length)) }
}
finally {
    Restore-UserDock
}
