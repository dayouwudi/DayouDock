# Test of the top bar on the published build. The bar must reserve the strip along the top edge (the work area starts
# below it, maximized windows leave it room), show time, date, battery and network, switch the Windows taskbar to
# auto-hide when asked for, and give the strip back when DayouDock ends. Swaps in a test config, reads facts (the
# taskbar's state, the work area, the order of windows) and asks the bar for a picture of itself, so it needs no free
# screen. A Notepad of its own and full-screen pictures are added only when the user has been away for a few minutes,
# or with -Always. Puts the user's config and the taskbar's state back.
param([string]$Exe = '', [switch]$Always, [int]$IdleMinutes = 3)
$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [Text.Encoding]::UTF8
$root = (Resolve-Path "$PSScriptRoot\..").Path
if (-not $Exe) { $Exe = if (Test-Path "$root\dist\DayouDock.exe") { "$root\dist\DayouDock.exe" } else { "$root\src\DayouDock\bin\Release\net10.0-windows\win-x64\DayouDock.exe" } }
$out = "$PSScriptRoot\out"
[void][IO.Directory]::CreateDirectory($out)
Get-ChildItem $out -Filter 't*-*.png' -ErrorAction SilentlyContinue | Remove-Item
$dataDir = Join-Path $env:LOCALAPPDATA 'DayouDock'
$config = Join-Path $dataDir 'config.json'
$log = Join-Path $dataDir 'log.txt'

Add-Type -TypeDefinition @'
using System; using System.Runtime.InteropServices;
public static class TopTestNative {
    [StructLayout(LayoutKind.Sequential)] public struct RECT { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] public struct APPBARDATA { public int cbSize; public IntPtr hWnd; public uint uCallbackMessage, uEdge; public RECT rc; public IntPtr lParam; }
    [DllImport("shell32.dll")] public static extern UIntPtr SHAppBarMessage(uint msg, ref APPBARDATA data);
    [DllImport("user32.dll")] public static extern bool SystemParametersInfoW(uint action, uint param, ref RECT pv, uint ini);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr FindWindowW(string cls, string title);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h, int cmd);
    [DllImport("user32.dll")] public static extern bool PostMessageW(IntPtr h, uint msg, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] public static extern bool SetProcessDpiAwarenessContext(IntPtr value);
}
'@
[void][TopTestNative]::SetProcessDpiAwarenessContext([IntPtr](-4))   # read and picture in physical pixels
Add-Type -AssemblyName System.Drawing, System.Windows.Forms

function Invoke-Dock { param([string[]]$DockArgs)
    $p = Start-Process -FilePath $Exe -ArgumentList $DockArgs -Wait -PassThru -WindowStyle Hidden
    if ($p.ExitCode -ne 0) { "   (diagnostics exit code $($p.ExitCode): see $(Join-Path $env:TEMP 'glassdock-diagnostics.log'))" }
}
function Taskbar-AutoHides {
    $a = New-Object TopTestNative+APPBARDATA
    $a.cbSize = [Runtime.InteropServices.Marshal]::SizeOf([type][TopTestNative+APPBARDATA])
    return (([TopTestNative]::SHAppBarMessage(4, [ref]$a).ToUInt64() -band 1) -ne 0)
}
function Set-TaskbarAutoHide([bool]$enable) {
    $a = New-Object TopTestNative+APPBARDATA
    $a.cbSize = [Runtime.InteropServices.Marshal]::SizeOf([type][TopTestNative+APPBARDATA])
    $a.lParam = [IntPtr]$(if ($enable) { 3 } else { 2 })
    [void][TopTestNative]::SHAppBarMessage(10, [ref]$a)
}
function WorkArea {
    $r = New-Object TopTestNative+RECT
    [void][TopTestNative]::SystemParametersInfoW(0x30, 0, [ref]$r, 0)
    return "$($r.Left),$($r.Top) $($r.Right - $r.Left)x$($r.Bottom - $r.Top)"
}
function Get-Order { return @(& $Exe --poke zorder 2>$null | Where-Object { $_ -match '^[0-9A-F]{8}\s' }) }
function Describe-Bar {
    $h = [TopTestNative]::FindWindowW('DayouDock.LayeredWindow', 'DayouDock.TopBar')
    if ($h -eq [IntPtr]::Zero) { return "no window" }
    $r = New-Object TopTestNative+RECT
    [void][TopTestNative]::GetWindowRect($h, [ref]$r)
    return ('#{0:X8} at {1},{2} {3}x{4}' -f [int64]$h, $r.Left, $r.Top, ($r.Right - $r.Left), ($r.Bottom - $r.Top))
}
function Shot($name) {
    $b = [System.Windows.Forms.Screen]::PrimaryScreen.Bounds
    $bmp = New-Object System.Drawing.Bitmap $b.Width, $b.Height
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.CopyFromScreen($b.Location, [System.Drawing.Point]::Empty, $b.Size)
    $bmp.Save("$out\$name.png", [System.Drawing.Imaging.ImageFormat]::Png)
    $g.Dispose(); $bmp.Dispose()
}
function Show-Log {
    "--- log ($((Get-Item $log).LastWriteTime.ToString('HH:mm:ss'))) ---"
    Get-Content $log | Where-Object { $_ -match 'top bar|taskbar|WARN|ERROR|exiting|trimmed|ready in' } | ForEach-Object { $_.Substring(0, [Math]::Min(210, $_.Length)) }
}
function Set-Config([string]$extra) {
    '{"Version":1,"Edge":"Bottom","ShowMode":"Always","IconSize":64,"Magnification":1.6,"ShowRunningApps":true,"FirstRunDone":true,' +
        '"Pinned":[{"Target":"C:\\WINDOWS\\explorer.exe","Name":"Explorer"},{"Target":"shell:AppsFolder\\Microsoft.WindowsCalculator_8wekyb3d8bbwe!App","Name":"Calculator"}],' +
        '"Desktop":{"Enabled":true},' + $extra + '}' | Set-Content -Encoding UTF8 $config
}
function Start-Dock {
    Get-Process DayouDock -ErrorAction SilentlyContinue | Stop-Process -Force
    Start-Sleep -Milliseconds 500
    Remove-Item $log -ErrorAction SilentlyContinue
    Start-Process -FilePath $Exe
    $sw = [Diagnostics.Stopwatch]::StartNew()
    while ($sw.ElapsedMilliseconds -lt 20000) {
        if ((Test-Path $log) -and (Select-String -Path $log -Pattern 'its place is reserved|ready in|config could not' -Quiet)) { break }
        Start-Sleep -Milliseconds 50
    }
    Start-Sleep -Milliseconds 2500   # let the first paint and the startup trim finish
}
function End-Dock {
    $dock = [TopTestNative]::FindWindowW('DayouDock.LayeredWindow', 'DayouDock')
    [void][TopTestNative]::PostMessageW($dock, 0x0010, [IntPtr]::Zero, [IntPtr]::Zero)
    $sw = [Diagnostics.Stopwatch]::StartNew()
    while ($sw.ElapsedMilliseconds -lt 8000 -and (Get-Process DayouDock -ErrorAction SilentlyContinue)) { Start-Sleep -Milliseconds 100 }
}

$idleMs = [int](& "$PSScriptRoot\idle.ps1")
"inactive for $([math]::Round($idleMs / 1000)) s"
$taskbarBefore = Taskbar-AutoHides
$backup = $null
if (Test-Path $config) { $backup = [IO.File]::ReadAllText($config) }
try {
    # ---------------------------------------------------------------- quiet part
    "before: taskbar auto-hides $taskbarBefore, work area $(WorkArea)"
    Set-Config '"TopBar":{"Enabled":true},"HideTaskbar":true'
    Start-Dock
    Start-Sleep -Milliseconds 800
    "with the bar: $(Describe-Bar)   (expected: at 0,0 1920x30)"
    "work area with the bar: $(WorkArea)   (expected: 0,30 1920x1050: the strip along the top is the bar's)"
    "taskbar auto-hides: $(Taskbar-AutoHides)   (expected True)"
    $order = Get-Order
    $bar = @($order | Where-Object { $_ -match 'DayouDock.TopBar' })[0]
    $maximized = @($order | Where-Object { $_ -match '19\d\dx\d+\s+at -\d+,-?\d+' } | Select-Object -First 1)
    "the bar in the order of windows (front first): line #$(if ($bar) { [array]::IndexOf($order, $bar) } else { -1 })"
    if ($maximized.Count -gt 0) { "a maximized window now: $($maximized[0].Substring(0, [Math]::Min(90, $maximized[0].Length)))   (expected: its top edge at about 21, i.e. below the bar)" }
    Invoke-Dock @('--topbar-snapshot', "$out\t1-topbar")
    Invoke-Dock @('--snapshot', "$out\t2-dock")
    $proc = Get-Process DayouDock -ErrorAction SilentlyContinue | Select-Object -First 1
    "private = $([math]::Round($proc.PrivateMemorySize64 / 1MB, 1)) MB, working set = $([math]::Round($proc.WorkingSet64 / 1MB, 1)) MB"
    Show-Log

    End-Dock
    "after DayouDock ended: $(Describe-Bar), work area $(WorkArea)   (expected: no window, work area back to the top)"

    # The bar switched off.
    Set-Config '"TopBar":{"Enabled":false},"HideTaskbar":false'
    Start-Dock
    "bar switched off: $(Describe-Bar), work area $(WorkArea)   (expected: no window, work area at the top)"
    Show-Log
    End-Dock

    # ---------------------------------------------------------------- part that needs the screen
    if (-not $Always -and $idleMs -lt $IdleMinutes * 60000) { "the part with a Notepad and pictures of the screen was skipped: the user is at the machine (use -Always to run it)"; return }
    Set-Config '"TopBar":{"Enabled":true},"HideTaskbar":true'
    Start-Dock
    Shot 't3-screen'
    $notepads = @(Get-Process Notepad -ErrorAction SilentlyContinue | ForEach-Object { $_.Id })
    Start-Process -FilePath notepad.exe | Out-Null
    $handle = [IntPtr]::Zero
    foreach ($i in 1..40) {
        Start-Sleep -Milliseconds 250
        $candidate = @(Get-Process Notepad -ErrorAction SilentlyContinue | Where-Object { $notepads -notcontains $_.Id -and $_.MainWindowHandle -ne 0 })
        if ($candidate.Count -gt 0) { $handle = $candidate[0].MainWindowHandle; break }
    }
    $notepads = @(Get-Process Notepad -ErrorAction SilentlyContinue | Where-Object { $notepads -notcontains $_.Id } | ForEach-Object { $_.Id })
    if ($handle -ne [IntPtr]::Zero) {
        [void][TopTestNative]::ShowWindow($handle, 3)      # maximized: below the bar
        Start-Sleep -Milliseconds 1500
        $r = New-Object TopTestNative+RECT
        [void][TopTestNative]::GetWindowRect($handle, [ref]$r)
        "Notepad maximized: at $($r.Left),$($r.Top) $($r.Right - $r.Left)x$($r.Bottom - $r.Top)   (expected: its top edge at about 21, below the bar)"
        Shot 't4-notepad'
        foreach ($id in $notepads) { $p = Get-Process -Id $id -ErrorAction SilentlyContinue; if ($p) { [void]$p.CloseMainWindow() } }
        Start-Sleep -Milliseconds 1200
        foreach ($id in $notepads) { $p = Get-Process -Id $id -ErrorAction SilentlyContinue; if ($p -and -not $p.HasExited) { $p.Kill() } }
        "test Notepad closed ($($notepads.Count) process(es))"
    }
    else { "no Notepad window came up" }
    Invoke-Dock @('--poke', 'trclick:1700,15', 'wait:1200')
    Shot 't5-menu'
    Invoke-Dock @('--poke', 'key:0x1B', 'wait:600')
    End-Dock
    Show-Log
}
finally {
    Get-Process DayouDock -ErrorAction SilentlyContinue | Stop-Process -Force
    if ((Taskbar-AutoHides) -ne $taskbarBefore) { Set-TaskbarAutoHide $taskbarBefore }
    if ($null -ne $backup) { [IO.File]::WriteAllText($config, $backup) } elseif (Test-Path $config) { Remove-Item $config }
}
