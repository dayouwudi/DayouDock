# Captures a region of the screen (physical pixels) after an optional delay and optional mouse move.
param(
    [int]$X = 0, [int]$Y = 690, [int]$W = 1920, [int]$H = 390,
    [string]$Out = "$PSScriptRoot\out\shot.png",
    [int]$DelayMs = 1500,
    [int]$MouseX = -1, [int]$MouseY = -1
)
Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class ShotNative {
    [DllImport("user32.dll")] public static extern bool SetProcessDpiAwarenessContext(IntPtr value);
    [DllImport("user32.dll")] public static extern bool SetCursorPos(int x, int y);
}
'@
[ShotNative]::SetProcessDpiAwarenessContext([IntPtr](-4)) | Out-Null
if ($MouseX -ge 0) { [ShotNative]::SetCursorPos($MouseX, $MouseY) | Out-Null }
Start-Sleep -Milliseconds $DelayMs
Add-Type -AssemblyName System.Drawing
$dir = Split-Path $Out
if ($dir -and -not (Test-Path $dir)) { New-Object System.IO.DirectoryInfo $dir | Out-Null; [void][System.IO.Directory]::CreateDirectory($dir) }
$bmp = New-Object System.Drawing.Bitmap $W, $H
$g = [System.Drawing.Graphics]::FromImage($bmp)
$g.CopyFromScreen($X, $Y, 0, 0, $bmp.Size)
$bmp.Save($Out, [System.Drawing.Imaging.ImageFormat]::Png)
$g.Dispose(); $bmp.Dispose()
"saved $Out"
