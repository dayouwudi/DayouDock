# Starts DayouDock and lists every top-level window it owns (class, title, visibility), to debug lookup.
$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [Text.Encoding]::UTF8
Add-Type -TypeDefinition @'
using System;
using System.Text;
using System.Collections.Generic;
using System.Runtime.InteropServices;
public static class DockDebug {
    public delegate bool EnumProc(IntPtr h, IntPtr l);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr FindWindowW(string c, string t);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetClassNameW(IntPtr h, StringBuilder s, int n);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetWindowTextW(IntPtr h, StringBuilder s, int n);
    [DllImport("user32.dll")] public static extern bool EnumWindows(EnumProc p, IntPtr l);
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    public static List<string> Find(uint pid) {
        var r = new List<string>();
        EnumWindows(delegate(IntPtr h, IntPtr l) {
            uint p; GetWindowThreadProcessId(h, out p);
            if (p != pid) return true;
            var c = new StringBuilder(256); var t = new StringBuilder(256);
            GetClassNameW(h, c, 256); GetWindowTextW(h, t, 256);
            r.Add(h + " class=[" + c + "] title=[" + t + "] visible=" + IsWindowVisible(h));
            return true;
        }, IntPtr.Zero);
        return r;
    }
}
'@
$exe = (Resolve-Path "$PSScriptRoot\..\src\DayouDock\bin\Release\net10.0-windows\win-x64\DayouDock.exe").Path
Get-Process DayouDock -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Milliseconds 300
Start-Process -FilePath $exe
Start-Sleep -Seconds 4
$proc = Get-Process DayouDock | Select-Object -First 1
"pid=$($proc.Id) mainWindowTitle=[$($proc.MainWindowTitle)] handle=$($proc.MainWindowHandle)"
[DockDebug]::Find([uint32]$proc.Id) | ForEach-Object { "  $_" }
"FindWindowW(class,title): " + [DockDebug]::FindWindowW("DayouDock.LayeredWindow", "DayouDock")
"FindWindowW(class,null):   " + [DockDebug]::FindWindowW("DayouDock.LayeredWindow", $null)
Get-Process DayouDock -ErrorAction SilentlyContinue | Stop-Process -Force
