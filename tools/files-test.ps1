# Interaction test for the files sheet (the dock's own listing of the folders chosen in its tabs), on the published
# build. Opens the sheet with a message, takes pictures of it, drives its list with keys and synthetic mouse messages,
# and checks what the dock's log says about each step. The dock runs with a configuration of the test's own; the user's
# is never touched (see test-config.ps1). The sheet really appears on screen for a few seconds; no real mouse or
# keyboard input is injected, and nothing is opened: no row is clicked, only tabs and empty space.
# The listing comes from this machine's own Desktop / Documents / Downloads (the default tabs), so the numbers vary.
param([int]$SettleMs = 3500, [string]$Exe = '', [switch]$Always)
$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [Text.Encoding]::UTF8
$root = (Resolve-Path "$PSScriptRoot\..").Path
if (-not $Exe) { $Exe = if (Test-Path "$root\dist\DayouDock.exe") { "$root\dist\DayouDock.exe" } else { "$root\src\DayouDock\bin\Release\net10.0-windows\win-x64\DayouDock.exe" } }
$out = "$PSScriptRoot\out"
[void][IO.Directory]::CreateDirectory($out)
Get-ChildItem $out -Filter 'f*-*.png' -ErrorAction SilentlyContinue | Remove-Item
. "$PSScriptRoot\test-config.ps1"
Assert-UserAway -Always:$Always
# Nothing kept, not a first run (which would show the welcome balloon), and no file tabs saved: the sheet shows its defaults.
'{"Version":1,"ShowMode":"Always","IconSize":64,"Magnification":1.6,"FirstRunDone":true,"Pinned":[]}' | Set-Content -Encoding UTF8 $config

Add-Type -TypeDefinition @'
using System; using System.Runtime.InteropServices;
public static class FilesNative {
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr FindWindowW(string cls, string title);
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] public static extern IntPtr SetThreadDpiAwarenessContext(IntPtr ctx);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT rect);
    [StructLayout(LayoutKind.Sequential)] public struct RECT { public int Left, Top, Right, Bottom; }
}
'@
# Geometry in dip from the dock's own numbers (shadow margin 20, plate side pad 22, icons 64 with gaps of 11), scaled by
# what the dock logged for this screen; the icon row's centre sits 62 dip above the window's bottom edge.
$scale = 1.0
function Px($dip) { [int][Math]::Round($dip * $scale) }
function Icon-Point($index) {
    $r = New-Object FilesNative+RECT
    if (-not [FilesNative]::GetWindowRect([FilesNative]::FindWindowW('DayouDock.LayeredWindow', 'DayouDock'), [ref]$r)) { return @{ X = 0; Y = 0 } }
    return @{ X = (Px 20) + (Px 22) + $index * ((Px 64) + (Px 11)) + [int]((Px 64) / 2); Y = ($r.Bottom - $r.Top) - (Px 62) }
}

function Invoke-Dock { param([string[]]$DockArgs)
    $p = Start-Process -FilePath $Exe -ArgumentList $DockArgs -Wait -PassThru -WindowStyle Hidden
    if ($p.ExitCode -ne 0) { "   (diagnostics exit code $($p.ExitCode): see $(Join-Path $env:TEMP 'glassdock-diagnostics.log'))" }
}
function Test-SheetShown {
    $h = [FilesNative]::FindWindowW('DayouDock.LayeredWindow', 'DayouDock.Files')
    return ($h -ne [IntPtr]::Zero -and [FilesNative]::IsWindowVisible($h))
}
function Get-LastLog { param([string]$Pattern)
    $hit = Select-String -Path $log -Pattern $Pattern | Select-Object -Last 1
    if ($hit) { return ($hit.Line -replace '^\d{4}-\d{2}-\d{2} \d{2}:\d{2}:\d{2}\.\d{3} ', '') }
    return "(no line like '$Pattern')"
}
# The sheet's picture line carries the rectangles of its tabs ("tab rects x,y,w,h | x,y,w,h | ... plus x,y,w,h, ..."): the clicks go there.
function Get-TabRects {
    $line = Get-LastLog 'files sheet: picture .*tab rects .* plus'
    if ($line -notmatch 'tab rects (.*?) plus ') { return @() }
    return @(($Matches[1].TrimEnd(',', ' ') -split ' \| ') | ForEach-Object {
            $v = $_ -split ',' | ForEach-Object { [int]$_ }
            [pscustomobject]@{ X = $v[0]; Y = $v[1]; W = $v[2]; H = $v[3] }
        })
}

Get-Process DayouDock -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Milliseconds 400

try {
    $sw = [Diagnostics.Stopwatch]::StartNew()
    # The sheet closes when the pointer and the focus both leave it; the test drives it with messages, so ask it to stay put.
    $env:GLASSDOCK_TEST_HOLD = '1'
    Start-Process -FilePath $Exe
    Remove-Item Env:GLASSDOCK_TEST_HOLD
    $ready = $false
    while ($sw.ElapsedMilliseconds -lt 20000) {
        if ((Test-Path $log) -and (Select-String -Path $log -Pattern 'ready in' -Quiet)) { $ready = $true; break }
        Start-Sleep -Milliseconds 50
    }
    "dock started: $ready"
    Start-Sleep -Milliseconds 2500

    # The files entry goes to the head of the dock by itself (the configuration never had it): the log says so, and a
    # click on the first icon opens the sheet. No move before the click, so no icon is magnified and the rest positions hold.
    "files entry: $(Get-LastLog 'files entry: .*')   (expected: put at the head of the dock)"
    $m = Select-String -Path $log -Pattern ' dpi ([0-9.]+),' | Select-Object -First 1
    if ($m) { $scale = [double]$m.Matches[0].Groups[1].Value }
    # Without this a non-dpi-aware test process gets logical pixels from GetWindowRect and aims its clicks above the icons.
    [void][FilesNative]::SetThreadDpiAwarenessContext([IntPtr](-4))
    $pt = Icon-Point 0
    Invoke-Dock @('--poke', "down:$($pt.X),$($pt.Y)", "up:$($pt.X),$($pt.Y)", 'wait:1500')
    "sheet shown after a click on the first icon (scale $scale): $(Test-SheetShown)   (expected True)"
    "clicked: $(Get-LastLog 'files sheet: opened; .*')   (expected: opened, tab 0)"
    Invoke-Dock @('--poke', 'fkey:esc', 'wait:1200')
    "sheet shown after Esc: $(Test-SheetShown)   (expected False)"
    [void](Invoke-Dock @('--snapshot', "$out\f0a-dock-with-the-files-entry"))

    $f = { param([string]$Name) "fsnap:$out\$Name" }
    # The early picture shows how quickly what is in view is complete: the first opening has to read the folders first
    # (the log says how many entries that took and how long); a later opening should look finished at once.
    Invoke-Dock @('--poke', 'files', 'wait:1500', (& $f 'f0-first-open'), "wait:$SettleMs", (& $f 'f1-open'))
    "sheet shown after opening: $(Test-SheetShown)   (expected True)"
    "opened: $(Get-LastLog 'files sheet: opened; .*')   (expected: 3 default categories (Desktop, Documents, Downloads), tab 0)"
    "read: $(Get-LastLog 'files sheet: read .*')   (expected: all folders, a few entries, some ms; no folder skipped)"
    $field = [FilesNative]::FindWindowW('DayouDock.Search', 'DayouDock.Search')
    "the search field is shown above the sheet: $($field -ne [IntPtr]::Zero -and [FilesNative]::IsWindowVisible($field))   (expected True)"
    $tabs = Get-TabRects
    $tabList = (@($tabs | ForEach-Object { '{0},{1},{2},{3}' -f $_.X, $_.Y, $_.W, $_.H }) -join ' | ')
    "tabs found from the picture line: $($tabs.Count) at $tabList   (expected 4: all folders + the 3 defaults, in a row at the top)"

    # Keys of the list: Down moves the highlight, the log says where it is.
    Invoke-Dock @('--poke', 'fkey:down', 'wait:200', 'fkey:down', 'wait:300', (& $f 'f2-hover'))
    "two Downs: $(Get-LastLog 'files sheet: key -> hover .*')   (expected hover 1, scroll 0, when 2 or more entries are listed)"

    # The search field: what it says cuts the list down to what is found in the paths.
    Invoke-Dock @('--poke', 'ftype:zzzzq', 'wait:600', (& $f 'f3-nothing'))
    "looking for what nothing contains: $(Get-LastLog "files sheet: looking for 'zzzzq'.*")   (expected: 0 of all)"
    Invoke-Dock @('--poke', 'ftype:desktop', 'wait:600', (& $f 'f4-search'))
    "looking for 'desktop' (in the paths of the Desktop folder's entries): $(Get-LastLog "files sheet: looking for 'desktop'.*")   (expected: some of all, fewer when the other folders have files too; 0 is right on a machine whose Desktop is empty)"
    Invoke-Dock @('--poke', 'fkey:down', 'wait:300')
    "a Down with a query: $(Get-LastLog 'files sheet: key -> hover .*')   (expected hover 1 when 2 or more hits, 0 otherwise)"
    Invoke-Dock @('--poke', 'ftype:', 'wait:400')
    "cleared: $(Get-LastLog 'files sheet: looking for .*')   (expected: all of all)"
    Invoke-Dock @('--poke', 'fwheel:-360', 'wait:700', (& $f 'f5-scrolled'))

    # Tabs: a click on the second one shows that folder alone; one on the first shows every folder again.
    if ($tabs.Count -ge 2) {
        $t = $tabs[1]; $cx = $t.X + [int]($t.W / 2); $cy = $t.Y + [int]($t.H / 2)
        Invoke-Dock @('--poke', "fmove:$cx,$cy", 'wait:150', (& $f 'f6-tab-hover'), "fdown:$cx,$cy", "fup:$cx,$cy", "wait:$SettleMs", (& $f 'f7-tab'))
        "second tab clicked: $(Get-LastLog 'files sheet: tab \d+ .*')   (expected tab 1 ('Desktop' or its Chinese name), 1 root)"
        # Back on the first tab: a listing older than 20 s is read again in the background, the old list staying on screen
        # meanwhile; the log says "again" when the new reading is complete. Wait first until the first reading is that old.
        $readLine = Get-LastLog 'files sheet: read .*'
        if ($readLine -match '^(\d{2}:\d{2}:\d{2})') {
            $readAt = [datetime]::ParseExact($Matches[1], 'HH:mm:ss', $null)
            $age = ([datetime]::Now - $readAt).TotalSeconds
            if ($age -lt 21) { Start-Sleep -Milliseconds ([int]((21 - $age) * 1000)) }
        }
        $t0 = $tabs[0]; $cx = $t0.X + [int]($t0.W / 2); $cy = $t0.Y + [int]($t0.H / 2)
        Invoke-Dock @('--poke', "fmove:$cx,$cy", "fdown:$cx,$cy", "fup:$cx,$cy", 'wait:800')
        "first tab clicked: $(Get-LastLog 'files sheet: tab \d+ .*')   (expected tab 0 (all folders), 3 roots, the old list still listed)"
        $sw2 = [Diagnostics.Stopwatch]::StartNew()
        while ($sw2.ElapsedMilliseconds -lt 6000 -and -not (Select-String -Path $log -Pattern 'read all folders again' -Quiet)) { Start-Sleep -Milliseconds 100 }
        "read again: $(Get-LastLog 'files sheet: read .* again.*')   (expected: read all folders again: N entries in some ms, N the same as before)"
    }
    else { "tabs not found in the log: the tab clicks were skipped   (expected: 4 tabs)" }

    # Esc with nothing in the field closes the sheet.
    Invoke-Dock @('--poke', 'fkey:esc', 'wait:900')
    "sheet shown after Esc: $(Test-SheetShown)   (expected False)"

    # Reopened: the listing read before is kept for a while, so it should be complete at once.
    Invoke-Dock @('--poke', 'files', 'wait:400', (& $f 'f8-reopened-400ms'), 'wait:1500')
    "reopened: $(Get-LastLog 'files sheet: opened; .*')   (expected: N of N listed, no 'still reading')"
    # A right-click where nothing is (the title row) closes it, as a click elsewhere would.
    Invoke-Dock @('--poke', 'frclick:30,20', 'wait:900')
    "sheet shown after a right-click on nothing: $(Test-SheetShown)   (expected False)"

    # Second pass without the hold: the field has the focus when the sheet comes up and keeps it up while it has; Esc lets go.
    Get-Process DayouDock -ErrorAction SilentlyContinue | Stop-Process -Force
    Start-Sleep -Milliseconds 500
    Start-Process -FilePath $Exe
    $ready = $false
    $sw.Restart()
    # The dock keeps the previous run's log as log.previous.txt and starts a fresh log.txt: the new run's line is the only one.
    while ($sw.ElapsedMilliseconds -lt 20000) {
        if ((Test-Path $log) -and (Select-String -Path $log -Pattern 'ready in' -Quiet)) { $ready = $true; break }
        Start-Sleep -Milliseconds 50
    }
    "dock restarted: $ready"
    Start-Sleep -Milliseconds 2500
    Invoke-Dock @('--poke', 'files', 'wait:2500', 'fmove:150,175', 'fleave', 'wait:1200')
    "sheet shown after the pointer left while the field holds the focus: $(Test-SheetShown)   (expected True: the field keeps it up)"
    Invoke-Dock @('--poke', 'fkey:esc', 'wait:900')
    "sheet shown after Esc: $(Test-SheetShown)   (expected False)"
    "--- dock log (files sheet, this run) ---"
    $hits = @(Select-String -Path $log -Pattern 'files sheet|ERROR|WARN')
    "lines of this run: $($hits.Count)   (expected: several, none with ERROR or WARN)"
    $hits | ForEach-Object { $line = $_.Line; $line.Substring(0, [Math]::Min(200, $line.Length)) }
}
finally {
    Restore-UserDock
}
