# Read-only environment survey for DayouDock (Phase 0).
$ErrorActionPreference = 'SilentlyContinue'
[Console]::OutputEncoding = [Text.Encoding]::UTF8

"=== OS / shell ==="
$os = Get-CimInstance Win32_OperatingSystem
"Caption: $($os.Caption)  Version: $($os.Version)  Build: $($os.BuildNumber)  DisplayVersion: $($os.DisplayVersion)  Arch: $($os.OSArchitecture)"
"PowerShell: $($PSVersionTable.PSVersion)  ExecutionPolicy(CurrentUser/LocalMachine): $(Get-ExecutionPolicy -Scope CurrentUser)/$(Get-ExecutionPolicy -Scope LocalMachine)"
$explorer = Get-Process explorer
"explorer.exe: $(if ($explorer) { "running, session $($explorer[0].SessionId)" } else { "NOT running" })  this session: $((Get-Process -Id $PID).SessionId)  UserInteractive: $([Environment]::UserInteractive)"

"=== Hardware ==="
$cpu = Get-CimInstance Win32_Processor
"CPU: $($cpu.Name)  LogicalCores: $($cpu.NumberOfLogicalProcessors)"
"RAM(GB): $([math]::Round((Get-CimInstance Win32_ComputerSystem).TotalPhysicalMemory/1GB,1))"
Get-CimInstance Win32_VideoController | ForEach-Object { "GPU: $($_.Name)  driver=$($_.DriverVersion)  mode=$($_.CurrentHorizontalResolution)x$($_.CurrentVerticalResolution)@$($_.CurrentRefreshRate)Hz" }

"=== Disk C: ==="
Get-PSDrive C | ForEach-Object { "Free(GB): $([math]::Round($_.Free/1GB,1))  Used(GB): $([math]::Round($_.Used/1GB,1))" }

"=== Transparency / theme ==="
$p = Get-ItemProperty 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize'
"EnableTransparency=$($p.EnableTransparency)  AppsUseLightTheme=$($p.AppsUseLightTheme)  SystemUsesLightTheme=$($p.SystemUsesLightTheme)"

"=== Displays (physical pixels) + taskbar ==="
Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class DayouDockSurvey {
    [StructLayout(LayoutKind.Sequential)] public struct POINT { public int X; public int Y; }
    [StructLayout(LayoutKind.Sequential)] public struct RECT { public int L; public int T; public int R; public int B; }
    [StructLayout(LayoutKind.Sequential)] public struct APPBARDATA {
        public int cbSize; public IntPtr hWnd; public uint uCallbackMessage; public uint uEdge; public RECT rc; public IntPtr lParam;
    }
    [DllImport("user32.dll")] public static extern bool SetProcessDpiAwarenessContext(IntPtr value);
    [DllImport("user32.dll")] public static extern IntPtr MonitorFromPoint(POINT pt, uint flags);
    [DllImport("shcore.dll")] public static extern int GetDpiForMonitor(IntPtr hmon, int type, out uint dpiX, out uint dpiY);
    [DllImport("shell32.dll")] public static extern UIntPtr SHAppBarMessage(uint dwMessage, ref APPBARDATA pData);
}
'@
[DayouDockSurvey]::SetProcessDpiAwarenessContext([IntPtr](-4)) | Out-Null
Add-Type -AssemblyName System.Windows.Forms
foreach ($s in [System.Windows.Forms.Screen]::AllScreens) {
    $pt = New-Object DayouDockSurvey+POINT
    $pt.X = $s.WorkingArea.X + [int]($s.WorkingArea.Width / 2); $pt.Y = $s.WorkingArea.Y + [int]($s.WorkingArea.Height / 2)
    $dpiX = 0; $dpiY = 0
    [DayouDockSurvey]::GetDpiForMonitor([DayouDockSurvey]::MonitorFromPoint($pt, 1), 0, [ref]$dpiX, [ref]$dpiY) | Out-Null
    "{0} bounds={1}x{2}@({3},{4}) work={5}x{6}@({7},{8}) primary={9} dpi={10}" -f $s.DeviceName, $s.Bounds.Width, $s.Bounds.Height, $s.Bounds.X, $s.Bounds.Y, $s.WorkingArea.Width, $s.WorkingArea.Height, $s.WorkingArea.X, $s.WorkingArea.Y, $s.Primary, $dpiX
}
$abd = New-Object DayouDockSurvey+APPBARDATA
$abd.cbSize = [Runtime.InteropServices.Marshal]::SizeOf($abd)
$r = [DayouDockSurvey]::SHAppBarMessage(5, [ref]$abd)
"Taskbar: edge=$(@('left','top','right','bottom')[$abd.uEdge]) rect=($($abd.rc.L),$($abd.rc.T))-($($abd.rc.R),$($abd.rc.B))"

"=== Already running dock/widget/shell tools ==="
$hits = Get-Process | Where-Object { $_.ProcessName -match 'dock|seelen|rainmeter|rocket|nexus|bitdock|translucent|wallpaper|lively|glint|^azr|muelle|startallback|start11|windhawk' }
if ($hits) { $hits | ForEach-Object { "$($_.ProcessName) pid=$($_.Id)" } } else { "(none)" }

"=== Network proxy (for downloads) ==="
$i = Get-ItemProperty 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Internet Settings'
"ProxyEnable=$($i.ProxyEnable)  ProxyServer=$($i.ProxyServer)  AutoConfigURL=$($i.AutoConfigURL)"
