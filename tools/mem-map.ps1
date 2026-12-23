# Lists where a process's committed private memory lives, grouped by allocation base (largest first).
# Starts DayouDock, lets it settle (entrance, icon loading, the one-time memory trim), dumps, then stops it
# and starts the user's dock again. With -ProcessId it dumps a running one and touches nothing.
param([string]$Exe = '', [int]$SettleSeconds = 8, [int]$Top = 25, [int]$ProcessId = 0)
$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [Text.Encoding]::UTF8
$root = (Resolve-Path "$PSScriptRoot\..").Path
if (-not $Exe) { $Exe = "$root\dist\DayouDock.exe" }

Add-Type -TypeDefinition @'
using System; using System.Collections.Generic; using System.Runtime.InteropServices;
public static class MemMapNative {
    [StructLayout(LayoutKind.Sequential)]
    public struct MBI { public IntPtr BaseAddress, AllocationBase; public uint AllocationProtect; public ushort PartitionId; public IntPtr RegionSize; public uint State, Protect, Type; }
    [DllImport("kernel32.dll", SetLastError = true)] static extern IntPtr OpenProcess(uint access, bool inherit, int pid);
    [DllImport("kernel32.dll")] static extern int VirtualQueryEx(IntPtr h, IntPtr addr, out MBI mbi, IntPtr len);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);

    // Returns [allocationBase, committedPrivateBytes, firstProtect] for every private allocation, largest first.
    public static List<long[]> Dump(int pid) {
        var result = new List<long[]>();
        IntPtr h = OpenProcess(0x0400 | 0x0010, false, pid);   // QUERY_INFORMATION | VM_READ
        if (h == IntPtr.Zero) throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
        var sizes = new Dictionary<long, long>();
        var protects = new Dictionary<long, uint>();
        int size = Marshal.SizeOf(typeof(MBI));
        long addr = 0;
        while (true) {
            MBI mbi;
            if (VirtualQueryEx(h, (IntPtr)addr, out mbi, (IntPtr)size) == 0) break;
            if (mbi.State == 0x1000 && mbi.Type == 0x20000 && (mbi.Protect & 0x101) == 0) {
                long key = mbi.AllocationBase.ToInt64();
                sizes[key] = (sizes.ContainsKey(key) ? sizes[key] : 0) + mbi.RegionSize.ToInt64();
                if (!protects.ContainsKey(key)) protects[key] = mbi.Protect;
            }
            long next = mbi.BaseAddress.ToInt64() + mbi.RegionSize.ToInt64();
            if (next <= addr) break;
            addr = next;
        }
        CloseHandle(h);
        foreach (var pair in sizes) result.Add(new long[] { pair.Key, pair.Value, protects[pair.Key] });
        result.Sort((a, b) => b[1].CompareTo(a[1]));
        return result;
    }
}
'@

if ($ProcessId -ne 0) {
    $p = Get-Process -Id $ProcessId
    $rows = [MemMapNative]::Dump($p.Id)
    $total = 0; foreach ($r in $rows) { $total += $r[1] }
    "process private bytes = $([math]::Round($p.PrivateMemorySize64 / 1MB, 1)) MB; committed private regions = $([math]::Round($total / 1MB, 1)) MB in $($rows.Count) allocations"
    foreach ($r in $rows | Select-Object -First $Top) { "  {1,8:N1} MB  base=0x{0:X12}  protect=0x{2:X}" -f $r[0], ($r[1] / 1MB), $r[2] }
    return
}
Get-Process DayouDock -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Milliseconds 400
try {
    $p = Start-Process -FilePath $Exe -PassThru
    Start-Sleep -Seconds $SettleSeconds
    $p.Refresh()
    $rows = [MemMapNative]::Dump($p.Id)
    $total = 0; foreach ($r in $rows) { $total += $r[1] }
    "process private bytes = $([math]::Round($p.PrivateMemorySize64 / 1MB, 1)) MB; committed private regions = $([math]::Round($total / 1MB, 1)) MB in $($rows.Count) allocations"
    "top $Top allocations:"
    foreach ($r in $rows | Select-Object -First $Top) {
        "  {1,8:N1} MB  base=0x{0:X12}  protect=0x{2:X}" -f $r[0], ($r[1] / 1MB), $r[2]
    }
}
finally {
    Get-Process DayouDock -ErrorAction SilentlyContinue | Stop-Process -Force
    & "$PSScriptRoot\start-dock.ps1"
}
