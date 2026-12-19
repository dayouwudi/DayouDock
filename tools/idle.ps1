# Milliseconds since the user last touched mouse or keyboard. Tests that would get in the way (windows popping up,
# the desktop being toggled) only run when the user has been away for a while.
$ErrorActionPreference = 'Stop'
Add-Type -TypeDefinition @'
using System; using System.Runtime.InteropServices;
public static class IdleNative {
    [StructLayout(LayoutKind.Sequential)] public struct LASTINPUTINFO { public uint cbSize; public uint dwTime; }
    [DllImport("user32.dll")] public static extern bool GetLastInputInfo(ref LASTINPUTINFO info);
}
'@
$info = New-Object IdleNative+LASTINPUTINFO
$info.cbSize = 8
[void][IdleNative]::GetLastInputInfo([ref]$info)
[Environment]::TickCount - $info.dwTime
