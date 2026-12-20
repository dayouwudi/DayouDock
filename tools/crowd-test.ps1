# Interaction test for a dock that is too full, on the published build. Starts the dock with a configuration of the
# test's own (see test-config.ps1) with 25 kept icons (24 pinned apps and the "more apps" entry), which leaves room for
# a handful of running apps. The apps that happen to run, plus ten small Windows tools the test starts and closes again
# (only those processes), are the running apps: the dock shrinks step by step as they open, then keeps the ones used
# longest ago behind its overflow entry, brings one out when it is chosen in the sheet, and grows again as they close.
# Checks the log at each step, drives the dock and the sheet with synthetic mouse messages, and takes pictures.
# The ten windows really appear on screen: the test runs by itself only once the user has been away for a few minutes.
param([string]$Exe = '', [switch]$Always)
$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [Text.Encoding]::UTF8
$root = (Resolve-Path "$PSScriptRoot\..").Path
if (-not $Exe) { $Exe = if (Test-Path "$root\dist\DayouDock.exe") { "$root\dist\DayouDock.exe" } else { "$root\src\DayouDock\bin\Release\net10.0-windows\win-x64\DayouDock.exe" } }
$out = "$PSScriptRoot\out"
[void][IO.Directory]::CreateDirectory($out)
Get-ChildItem $out -Filter 'c[0-9]-*.png' -ErrorAction SilentlyContinue | Remove-Item
. "$PSScriptRoot\test-config.ps1"
Assert-UserAway -Always:$Always

Add-Type -TypeDefinition @'
using System; using System.Runtime.InteropServices;
public static class CrowdTestNative {
    [StructLayout(LayoutKind.Sequential)] public struct RECT { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr FindWindowW(string cls, string title);
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT rect);
    [DllImport("user32.dll")] public static extern bool SetProcessDpiAwarenessContext(IntPtr value);
}
'@
[void][CrowdTestNative]::SetProcessDpiAwarenessContext([IntPtr](-4))   # window sizes in real pixels, as the dock sees them
function Px($dip) { [int][Math]::Round($dip * 1.25) }   # the test is written for the 125 % of this screen

function Invoke-Dock { param([string[]]$DockArgs)
    $p = Start-Process -FilePath $Exe -ArgumentList $DockArgs -Wait -PassThru -WindowStyle Hidden
    if ($p.ExitCode -ne 0) { "   (diagnostics exit code $($p.ExitCode): see $(Join-Path $env:TEMP 'glassdock-diagnostics.log'))" }
}
function Test-SheetShown {
    $h = [CrowdTestNative]::FindWindowW('DayouDock.LayeredWindow', 'DayouDock.Picker')
    return ($h -ne [IntPtr]::Zero -and [CrowdTestNative]::IsWindowVisible($h))
}
function Log-Lines($pattern) { Select-String -Path $log -Encoding UTF8 -Pattern $pattern }   # the log is UTF-8; PowerShell 5.1 would read it as ANSI
function Get-Waiting {   # the apps behind the overflow entry, as the log last listed them
    $line = Log-Lines 'wait behind the overflow entry: (.*)$' | Select-Object -Last 1
    if ($null -eq $line) { return @() }
    return @($line.Matches[0].Groups[1].Value -split ', ')
}
function Get-Size {   # the fitted icon size, as the log last told it
    $line = Log-Lines 'icons (do not fit at \d+ px on this edge: (\d+) px|fit again at (\d+) px)' | Select-Object -Last 1
    if ($null -eq $line) { return 0 }
    $groups = $line.Matches[0].Groups
    return [int]$(if ($groups[2].Value) { $groups[2].Value } else { $groups[3].Value })
}
function Start-Own($app) {
    # Created as the program it is, not through the shell: one that needs an administrator's rights then fails on the
    # spot instead of asking for them (and nobody may be there to answer).
    $start = New-Object System.Diagnostics.ProcessStartInfo
    $start.FileName = Join-Path $env:WINDIR "System32\$($app.Exe)"
    $start.UseShellExecute = $false
    try { $app.Process = [System.Diagnostics.Process]::Start($start) }
    catch { "   $($app.Exe) could not be started: $($_.Exception.InnerException.Message)"; $app.Process = $null }
}
function Stop-Own($app) {
    if ($app.Process -and -not $app.Process.HasExited) {
        [void]$app.Process.CloseMainWindow(); Start-Sleep -Milliseconds 700
        if (-not $app.Process.HasExited) { $app.Process.Kill() }
    }
}

# Small windows without side effects, each a program of its own that runs without an administrator's rights, so that
# each is one running app with a name of its own. The slowest to show their windows come first.
$own = @(
    @{ Exe = 'dxdiag.exe';    Name = 'Microsoft DirectX Diagnostic Tool' },
    @{ Exe = 'msinfo32.exe';  Name = 'System Information' },
    @{ Exe = 'dialer.exe';    Name = 'Microsoft Windows Phone Dialer' },
    @{ Exe = 'rekeywiz.exe';  Name = 'EFS REKEY wizard' },
    @{ Exe = 'colorcpl.exe';  Name = 'Microsoft Color Control Panel' },
    @{ Exe = 'sigverif.exe';  Name = 'File Signature Verification' },
    @{ Exe = 'cttune.exe';    Name = 'ClearType Tuner' },
    @{ Exe = 'sndvol.exe';    Name = 'Volume Mixer' },
    @{ Exe = 'winver.exe';    Name = 'Version Reporter Applet' },
    @{ Exe = 'charmap.exe';   Name = 'Character Map' }
)
$ownNames = @($own | ForEach-Object { $_.Name })

try {
    $items = (1..24 | ForEach-Object { '{"Target":"C:\\WINDOWS\\explorer.exe","Name":"Test ' + ('{0:D2}' -f $_) + '"}' }) -join ','
    '{"Version":1,"Edge":"Bottom","ShowMode":"Always","IconSize":64,"Magnification":1.6,"ShowRunningApps":true,"FirstRunDone":true,"Pinned":[' + $items + ']}' | Set-Content -Encoding UTF8 $config

    Get-Process DayouDock -ErrorAction SilentlyContinue | Stop-Process -Force
    Start-Sleep -Milliseconds 500
    $env:GLASSDOCK_TEST_HOLD = '1'
    Start-Process -FilePath $Exe
    Remove-Item Env:GLASSDOCK_TEST_HOLD
    $sw = [Diagnostics.Stopwatch]::StartNew()
    $started = Get-Date
    while ($sw.ElapsedMilliseconds -lt 20000) {
        if ((Test-Path $log) -and (Select-String -Path $log -Pattern 'ready in' -Quiet)) { break }
        Start-Sleep -Milliseconds 50
    }
    "dock started: $($sw.ElapsedMilliseconds -lt 20000)"
    "its configuration is the test's: $([bool](Log-Lines 'after loading the config \(24 pinned items\)'))   (expected True)"
    Start-Sleep -Milliseconds 2500
    $runningAtStart = @(Log-Lines 'ready in' | Select-Object -Last 1).Line -match 'ready in \d+ ms: (\d+) items'
    $foreign = [int]$Matches[1] - 25   # the apps that happen to run
    "kept icons: 25; running when the test begins: $foreign   icon size: $(Get-Size) px   (expected below 64: the edge of the screen is full)"

    # 1. Apps open one after another: the icons shrink step by step, and once the edge of the screen is full, the longest-unused wait.
    $sizes = @()
    foreach ($app in $own) {
        Assert-UserStillAway "opening $($app.Exe)"
        Start-Own $app
        Start-Sleep -Milliseconds 1800
        $sizes += Get-Size
    }
    Start-Sleep -Milliseconds 3500   # the two slow ones take a moment to show their windows
    $waiting = Get-Waiting
    "icon sizes as the ten apps opened: $($sizes -join ', ')   (expected to go down to 32 and stay there)"
    "waiting behind the overflow entry: $($waiting.Count): $($waiting -join ' | ')"
    $ownWaiting = @($waiting | Where-Object { $ownNames -contains $_ })
    "the test's own apps among them: $($ownWaiting.Count)   (expected 2 or more)"
    $crowdedAtStart = (Get-Process DayouDock | Select-Object -First 1).PrivateMemorySize64 / 1MB
    Invoke-Dock @('--snapshot', "$out\c1-dock")

    Assert-UserStillAway "step 1"
    # 2. The sheet of those apps, opened by the message the overflow entry's click sends too.
    Invoke-Dock @('--poke', 'running', 'wait:1500', "psnap:$out\c2-running")
    "running sheet shown: $(Test-SheetShown)   (expected True)"
    Invoke-Dock @('--poke', 'prclick:20,20', 'wait:900')
    "sheet after a right-click beside the tiles: $(Test-SheetShown)   (expected False)"

    Assert-UserStillAway "step 2"
    # 3. The entry itself: the last icon of the dock window as it is now, and a click on it. The pointer is taken out
    #    of the dock first: the real pointer may rest somewhere over it, and icons around it are then enlarged and moved.
    $rect = New-Object CrowdTestNative+RECT
    [void][CrowdTestNative]::GetWindowRect([CrowdTestNative]::FindWindowW('DayouDock.LayeredWindow', 'DayouDock'), [ref]$rect)
    $entryX = ($rect.Right - $rect.Left) - (Px 20) - (Px 22) - 20
    $entryY = ($rect.Bottom - $rect.Top) - (Px 20) - (Px 10) - 20
    Invoke-Dock @('--poke', 'leave', 'wait:600', "move:$entryX,$entryY", "down:$entryX,$entryY", "up:$entryX,$entryY", 'wait:1500', "psnap:$out\c3-running")
    "sheet shown after a click on the overflow entry: $(Test-SheetShown)   (expected True)"
    $clickWord = (Log-Lines 'click on .*' | Select-Object -Last 1).Line
    if ($clickWord) { "   as the dock saw it: $($clickWord.Substring($clickWord.IndexOf(']') + 2))" }

    Assert-UserStillAway "step 3"
    # 4. A click on one of the test's own apps in the sheet: the sheet closes, that app comes out, another goes in.
    if ($ownWaiting.Count -gt 0) {
        $index = [Array]::IndexOf($waiting, $ownWaiting[0])
        $tileX = [int](93.75 + ($index % 8) * 127.5 + 58.75)
        $tileY = [int](132.5 + [Math]::Floor($index / 8) * 135 + 31.25)
        Invoke-Dock @('--poke', "pdown:$tileX,$tileY", "pup:$tileX,$tileY", 'wait:1800')
        $after = Get-Waiting
        $entered = @($after | Where-Object { $waiting -notcontains $_ })
        "sheet shown after a click on '$($ownWaiting[0])': $(Test-SheetShown)   (expected False)"
        "switched to it (log): $([bool](Log-Lines "switching to '$([regex]::Escape($ownWaiting[0]))'"))   (expected True)"
        "waiting afterwards: $($after.Count): $($after -join ' | ')"
        "it is out and one other is in: $(($after.Count -eq $waiting.Count) -and ($after -notcontains $ownWaiting[0]) -and ($entered.Count -eq 1))   (expected True; in: $($entered -join ', '))"
        Invoke-Dock @('--snapshot', "$out\c4-dock")
    }
    else { "step 4 skipped: none of the test's own apps waits behind the overflow entry" }

    Assert-UserStillAway "step 4"
    # 5. The menu of a waiting app opens from the sheet, and the sheet stays under it when it is cancelled.
    $listing = if ($ownWaiting.Count -gt 0) { $after } else { $waiting }
    $ownAfter = @($listing | Where-Object { $ownNames -contains $_ })
    if ($ownAfter.Count -gt 0) {
        $index = [Array]::IndexOf($listing, $ownAfter[0])
        $tileX = [int](93.75 + ($index % 8) * 127.5 + 58.75)
        $tileY = [int](132.5 + [Math]::Floor($index / 8) * 135 + 31.25)
        Invoke-Dock @('--poke', 'running', 'wait:1500', "prclick:$tileX,$tileY", 'wait:600', 'key:0x1B', 'wait:600')
        "sheet still shown after a cancelled tile menu: $(Test-SheetShown)   (expected True)"
        Invoke-Dock @('--poke', 'prclick:20,20', 'wait:900')
    }

    Assert-UserStillAway "step 5"
    # 6. Nothing has changed for a few seconds: the pictures are made again for the size the icons settled at. That
    #    is what keeps them sharp; memory only comes out of it when the dock was wide before (here it is narrow from
    #    the start), so what is checked is that it happened and that memory did not grow.
    Start-Sleep -Milliseconds 3500
    $refit = Log-Lines 'pictures made again for (\d+) icons at (\d+) px: private ([\d.]+) MB' | Select-Object -Last 1
    if ($refit) {
        $crowdedAfter = (Get-Process DayouDock | Select-Object -First 1).PrivateMemorySize64 / 1MB
        $old = [double]$refit.Matches[0].Groups[3].Value
        "pictures made again for $($refit.Matches[0].Groups[1].Value) icons at $($refit.Matches[0].Groups[2].Value) px: private $old MB before, $([int]$crowdedAfter) MB after   (expected: made at 32 px, about the same memory)"
    }
    else { "the pictures were not made again yet after $([int]((Get-Date) - $started).TotalSeconds) s   (expected: made again at 32 px once the icons settled)" }
    Invoke-Dock @('--snapshot', "$out\c6-dock")

    Assert-UserStillAway "step 6"
    # 7. The apps close: fewer wait, and once all fit, the icons grow again.
    for ($i = $own.Count - 1; $i -ge 0; $i--) { Stop-Own $own[$i]; Start-Sleep -Milliseconds 1200 }
    Start-Sleep -Milliseconds 4500
    $lastFold = (Log-Lines 'the dock is full|every running app fits again' | Select-Object -Last 1).Line
    if ($lastFold) { "last word on the overflow entry: $($lastFold.Substring($lastFold.IndexOf(']') + 2))   (expected: every running app fits again)" }
    "grew again to: $(Get-Size) px   (expected more than 32)"
    Invoke-Dock @('--snapshot', "$out\c5-dock")

    Assert-UserStillAway "step 7"
    # 8. What the dock costs while idle.
    $process = Get-Process DayouDock | Select-Object -First 1
    $cpu = $process.TotalProcessorTime.TotalMilliseconds
    Start-Sleep -Seconds 10
    $process.Refresh()
    "idle over 10 s: cpu delta = $([int]($process.TotalProcessorTime.TotalMilliseconds - $cpu)) ms, private = $([int]($process.PrivateMemorySize64 / 1MB)) MB"

    "--- dock log (crowd lines) ---"
    Log-Lines 'do not fit|fit again|dock is full|fits again|app sheet: (the running|switching)|click|hover ->|pictures made again|WARN|ERROR' | ForEach-Object { $_.Line.Substring(0, [Math]::Min(190, $_.Line.Length)) } | Select-Object -Last 40
    Copy-Item $log "$out\crowd-log.txt" -Force   # the log as it was before a later test wrote over it
}
finally {
    foreach ($app in $own) { Stop-Own $app }
    Restore-UserDock
}
