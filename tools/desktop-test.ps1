# Test of our own desktop on the published build. Its window must sit above the Windows desktop (so over its icons) and
# below every other window, stay through "show the desktop" (what Win+D does), paint a chosen picture, and go away when
# it is switched off or when DayouDock ends. Swaps in a test config and puts the user's config back.
# The quiet part runs at any time: it reads the window's state and its place in the order of windows, asks it for a
# picture of itself (PrintWindow, so the screen itself need not be free), and measures what it costs while idle.
# The other part opens a Notepad of its own (closed again, that one process) and toggles the Windows desktop twice (all
# windows are minimized and restored): it runs only when the user has been away from mouse and keyboard for a few
# minutes, or with -Always.
param([string]$Exe = '', [switch]$Always, [switch]$SkipToggle, [int]$IdleMinutes = 3)
$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [Text.Encoding]::UTF8
$root = (Resolve-Path "$PSScriptRoot\..").Path
if (-not $Exe) { $Exe = if (Test-Path "$root\dist\DayouDock.exe") { "$root\dist\DayouDock.exe" } else { "$root\src\DayouDock\bin\Release\net10.0-windows\win-x64\DayouDock.exe" } }
$out = "$PSScriptRoot\out"
[void][IO.Directory]::CreateDirectory($out)
Get-ChildItem $out -Filter 'd*-*.png' -ErrorAction SilentlyContinue | Remove-Item
$dataDir = Join-Path $env:LOCALAPPDATA 'DayouDock'
$config = Join-Path $dataDir 'config.json'
$log = Join-Path $dataDir 'log.txt'
$picture = "$out\d-wallpaper-test.png"

Add-Type -TypeDefinition @'
using System; using System.Runtime.InteropServices;
public static class DeskTestNative {
    [StructLayout(LayoutKind.Sequential)] public struct RECT { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr FindWindowW(string cls, string title);
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] public static extern bool IsIconic(IntPtr h);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h, int cmd);
    [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr h, IntPtr dc, uint flags);
    [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] public static extern bool PostMessageW(IntPtr h, uint msg, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] public static extern bool SetProcessDpiAwarenessContext(IntPtr value);
}
'@
[void][DeskTestNative]::SetProcessDpiAwarenessContext([IntPtr](-4))   # pictures in physical pixels
Add-Type -AssemblyName System.Drawing, System.Windows.Forms

function Invoke-Dock { param([string[]]$DockArgs)
    $p = Start-Process -FilePath $Exe -ArgumentList $DockArgs -Wait -PassThru -WindowStyle Hidden
    if ($p.ExitCode -ne 0) { "   (diagnostics exit code $($p.ExitCode): see $(Join-Path $env:TEMP 'glassdock-diagnostics.log'))" }
}
function Shot($name) {
    # The screen as it is.
    $b = [System.Windows.Forms.Screen]::PrimaryScreen.Bounds
    $bmp = New-Object System.Drawing.Bitmap $b.Width, $b.Height
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.CopyFromScreen($b.Location, [System.Drawing.Point]::Empty, $b.Size)
    $bmp.Save("$out\$name.png", [System.Drawing.Imaging.ImageFormat]::Png)
    $g.Dispose(); $bmp.Dispose()
}
function Shot-Desktop($name) {
    # What our desktop window paints, whatever is in front of it on the screen.
    $h = DesktopWindow
    if ($h -eq [IntPtr]::Zero) { return "no window to picture" }
    $r = New-Object DeskTestNative+RECT
    [void][DeskTestNative]::GetWindowRect($h, [ref]$r)
    $bmp = New-Object System.Drawing.Bitmap ($r.Right - $r.Left), ($r.Bottom - $r.Top)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $dc = $g.GetHdc()
    $ok = [DeskTestNative]::PrintWindow($h, $dc, 2)
    $g.ReleaseHdc($dc)
    $bmp.Save("$out\$name.png", [System.Drawing.Imaging.ImageFormat]::Png)
    $g.Dispose(); $bmp.Dispose()
    return "pictured itself: $ok"
}
function DesktopWindow { [DeskTestNative]::FindWindowW('DayouDock.Desktop', $null) }
function Get-Order { return @(& $Exe --poke zorder 2>$null | Where-Object { $_ -match '^[0-9A-F]{8}\s' }) }
function Find-InOrder($order, [string]$handleOrName) {
    for ($i = 0; $i -lt $order.Count; $i++) { if ($order[$i].StartsWith($handleOrName) -or $order[$i] -match [regex]::Escape($handleOrName)) { return $i } }
    return -1
}
function Set-Config([string]$desktopJson) {
    '{"Version":1,"Edge":"Bottom","ShowMode":"Always","IconSize":64,"Magnification":1.6,"ShowRunningApps":true,"FirstRunDone":true,"Pinned":[' +
        '{"Target":"C:\\WINDOWS\\explorer.exe","Name":"Explorer"},' +
        '{"Target":"shell:AppsFolder\\Microsoft.WindowsCalculator_8wekyb3d8bbwe!App","Name":"Calculator"}],"Desktop":' + $desktopJson + '}' | Set-Content -Encoding UTF8 $config
}
function Start-Dock {
    Get-Process DayouDock -ErrorAction SilentlyContinue | Stop-Process -Force
    Start-Sleep -Milliseconds 500
    Remove-Item $log -ErrorAction SilentlyContinue
    Start-Process -FilePath $Exe
    $sw = [Diagnostics.Stopwatch]::StartNew()
    while ($sw.ElapsedMilliseconds -lt 20000) {
        if ((Test-Path $log) -and (Select-String -Path $log -Pattern 'own desktop: shown|own desktop: window\(s\) asked|config could not' -Quiet)) { break }
        Start-Sleep -Milliseconds 50
    }
    Start-Sleep -Milliseconds 2500   # let the first paint and the startup trim finish
}
function Show-Log {
    "--- log ($((Get-Item $log).LastWriteTime.ToString('HH:mm:ss'))) ---"
    Get-Content $log | Where-Object { $_ -match 'own desktop|WARN|ERROR|exiting|trimmed|wallpaper:' } | ForEach-Object { $_.Substring(0, [Math]::Min(210, $_.Length)) }
}
function Describe-Desktop {
    $h = DesktopWindow
    if ($h -eq [IntPtr]::Zero) { return "no window" }
    $r = New-Object DeskTestNative+RECT
    [void][DeskTestNative]::GetWindowRect($h, [ref]$r)
    return ('#{0:X8} visible {1}, minimized {2}, at {3},{4} {5}x{6}' -f [int64]$h, [DeskTestNative]::IsWindowVisible($h), [DeskTestNative]::IsIconic($h), $r.Left, $r.Top, ($r.Right - $r.Left), ($r.Bottom - $r.Top))
}
function Print-Order($order, [IntPtr]$notepad) {
    $d = Find-InOrder $order 'DayouDock.Desktop'
    $p = Find-InOrder $order 'Progman'
    $n = if ($notepad -ne [IntPtr]::Zero) { Find-InOrder $order ('{0:X8}' -f $notepad) } else { -1 }
    "order (front first): Notepad #$n, our desktop #$d, Windows desktop #$p   (expected: Notepad < our desktop < Windows desktop)"
    $between = @()
    if ($p -gt $d + 1 -and $d -ge 0) { $between = @($order[($d + 1)..($p - 1)]) }
    if ($between.Count -gt 0) { "between ours and the Windows desktop: $($between.Count) window(s): " + (($between | ForEach-Object { if ($_ -match '^\S+\s+(\S+)') { $Matches[1] } }) -join ', ') }
}
function Toggle-Desktop { $shell = New-Object -ComObject Shell.Application; $shell.ToggleDesktop() }

# A picture to tell the fitting modes apart: smaller than the screen, with a white border.
$bmp = New-Object System.Drawing.Bitmap 1200, 800
$g = [System.Drawing.Graphics]::FromImage($bmp)
$brush = New-Object System.Drawing.Drawing2D.LinearGradientBrush (New-Object System.Drawing.Point 0, 0), (New-Object System.Drawing.Point 1200, 800), ([System.Drawing.Color]::FromArgb(20, 40, 120)), ([System.Drawing.Color]::FromArgb(20, 150, 130))
$g.FillRectangle($brush, 0, 0, 1200, 800)
$font = New-Object System.Drawing.Font 'Microsoft YaHei UI', 64
$g.DrawString('DayouDock test wallpaper 1200 x 800', $font, [System.Drawing.Brushes]::White, 120, 320)
$g.DrawRectangle([System.Drawing.Pens]::White, 4, 4, 1191, 791)
$g.Dispose(); $bmp.Save($picture, [System.Drawing.Imaging.ImageFormat]::Png); $bmp.Dispose()

$idleMs = [int](& "$PSScriptRoot\idle.ps1")
"inactive for $([math]::Round($idleMs / 1000)) s"
$active = $Always -or $idleMs -ge $IdleMinutes * 60000

$backup = $null
if (Test-Path $config) { $backup = [IO.File]::ReadAllText($config) }
$toggled = $false
try {
    # ---------------------------------------------------------------- quiet part
    Set-Config '{}'
    Start-Dock
    "our desktop with the Windows wallpaper: $(Describe-Desktop)   (expected: visible True, minimized False, the whole monitor)"
    Print-Order (Get-Order) ([IntPtr]::Zero)
    "$(Shot-Desktop 'd1-desktop') -> d1-desktop.png"
    Show-Log

    # A picture of the user's own, in each fitting mode.
    foreach ($fit in 'Fill', 'Fit', 'Center') {
        Set-Config ('{"Wallpaper":"Picture","Path":"' + $picture.Replace('\', '\\') + '","Fit":"' + $fit + '"}')
        Start-Dock
        "$(Shot-Desktop "d7-picture-$fit") -> d7-picture-$fit.png (fitted $fit; $(Describe-Desktop))"
        if ($fit -eq 'Fill') { [void](Invoke-Dock @('--snapshot', "$out\d8-dock-on-picture")) }
    }
    Show-Log

    # Switched off: no window.
    Set-Config '{"Enabled":false}'
    Start-Dock
    "our desktop switched off: $(Describe-Desktop)   (expected no window)"

    # On again; what it costs while idle; then DayouDock ends the way it does from its menu.
    Set-Config '{}'
    Start-Dock
    "our desktop on again: $(Describe-Desktop)"
    $proc = Get-Process DayouDock -ErrorAction SilentlyContinue | Select-Object -First 1
    $cpu0 = $proc.TotalProcessorTime
    Start-Sleep -Seconds 6
    $proc.Refresh()
    "idle over 6 s: cpu delta = $([math]::Round(($proc.TotalProcessorTime - $cpu0).TotalMilliseconds)) ms, private = $([math]::Round($proc.PrivateMemorySize64 / 1MB, 1)) MB, working set = $([math]::Round($proc.WorkingSet64 / 1MB, 1)) MB"
    $dock = [DeskTestNative]::FindWindowW('DayouDock.LayeredWindow', 'DayouDock')
    [void][DeskTestNative]::PostMessageW($dock, 0x0010, [IntPtr]::Zero, [IntPtr]::Zero)
    $sw = [Diagnostics.Stopwatch]::StartNew()
    while ($sw.ElapsedMilliseconds -lt 8000 -and (Get-Process DayouDock -ErrorAction SilentlyContinue)) { Start-Sleep -Milliseconds 100 }
    "DayouDock ended by itself: $($null -eq (Get-Process DayouDock -ErrorAction SilentlyContinue)); our desktop afterwards: $(Describe-Desktop)   (expected no window)"
    Show-Log

    # ---------------------------------------------------------------- part that needs the screen
    if (-not $active) { "the part with Notepad and showing the desktop was skipped: the user is at the machine (use -Always to run it)"; return }
    Set-Config '{}'
    Start-Dock
    $notepads = @(Get-Process Notepad -ErrorAction SilentlyContinue | ForEach-Object { $_.Id })
    Start-Process -FilePath notepad.exe | Out-Null
    $handle = [IntPtr]::Zero
    foreach ($i in 1..40) {
        Start-Sleep -Milliseconds 250
        $candidate = @(Get-Process Notepad -ErrorAction SilentlyContinue | Where-Object { $notepads -notcontains $_.Id -and $_.MainWindowHandle -ne 0 })
        if ($candidate.Count -gt 0) { $handle = $candidate[0].MainWindowHandle; break }
    }
    $notepads = @(Get-Process Notepad -ErrorAction SilentlyContinue | Where-Object { $notepads -notcontains $_.Id } | ForEach-Object { $_.Id })
    "test Notepad window: $('{0:X8}' -f [int64]$handle), in front: $([DeskTestNative]::GetForegroundWindow() -eq $handle)"
    Start-Sleep -Milliseconds 1200
    Print-Order (Get-Order) $handle
    # A click on the desktop takes the focus from no window (a posted message goes straight to the window).
    Invoke-Dock @('--poke', 'dclick:1500,900', 'wait:400')
    "in front after a click on our desktop: $('{0:X8}' -f [int64][DeskTestNative]::GetForegroundWindow())   (expected: the Notepad)"
    [void][DeskTestNative]::ShowWindow($handle, 3)      # maximized: above our desktop
    Start-Sleep -Milliseconds 1500
    Shot 'd3-notepad'
    Print-Order (Get-Order) $handle
    [void][DeskTestNative]::ShowWindow($handle, 6)      # minimized: the desktop is uncovered
    Start-Sleep -Milliseconds 1500
    Shot 'd4-uncovered'
    Print-Order (Get-Order) $handle
    Invoke-Dock @('--poke', 'drclick:700,400', 'wait:1200')
    Shot 'd5-menu'
    Invoke-Dock @('--poke', 'key:0x1B', 'wait:600')
    Show-Log

    if (-not $SkipToggle) {
        # "Show the desktop", twice: ours must stay, the Windows desktop must not come to the front.
        Toggle-Desktop; $toggled = $true
        Start-Sleep -Milliseconds 2500
        "after showing the desktop: $(Describe-Desktop)"
        Shot 'd6-showdesktop'
        Print-Order (Get-Order) $handle
        Toggle-Desktop; $toggled = $false
        Start-Sleep -Milliseconds 2500
        "after showing the windows again: $(Describe-Desktop)"
        Shot 'd9-restored'
        Print-Order (Get-Order) $handle
    }
    else { "showing the desktop was skipped" }
    foreach ($id in $notepads) { $p = Get-Process -Id $id -ErrorAction SilentlyContinue; if ($p) { [void]$p.CloseMainWindow() } }
    Start-Sleep -Milliseconds 1200
    foreach ($id in $notepads) { $p = Get-Process -Id $id -ErrorAction SilentlyContinue; if ($p -and -not $p.HasExited) { $p.Kill() } }
    "test Notepad closed ($($notepads.Count) process(es))"
    Show-Log
}
finally {
    if ($toggled) { Toggle-Desktop }
    Get-Process DayouDock -ErrorAction SilentlyContinue | Stop-Process -Force
    if ($null -ne $backup) { [IO.File]::WriteAllText($config, $backup) } elseif (Test-Path $config) { Remove-Item $config }
}
