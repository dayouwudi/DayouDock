using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using DayouDock.Native;
using DayouDock.Rendering;

namespace DayouDock.Platform;

[ComImport, Guid("BCC18B79-BA16-442F-80C4-8A59C30C463B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IShellItemImageFactory
{
    [PreserveSig] int GetImage(SIZE size, int flags, out nint bitmap);
}

/// <summary>
/// Pulls the best available icon for any shell item (exe, shortcut, folder, document, UWP app)
/// through the shell's own image factory, so results match what Explorer shows.
/// </summary>
internal static unsafe class IconLoader
{
    private const int SIIGBF_BIGGERSIZEOK = 0x00000001;
    private const int SIIGBF_ICONONLY = 0x00000004;

    /// <summary>Returns a premultiplied 32-bpp icon, or null when the shell cannot provide one.</summary>
    public static Bitmap? Load(string parsingName, int size = 256)
    {
        try
        {
            // Released here rather than left to the finalizer: the app sheet reads hundreds of these from a thread
            // of its own, and objects made there should not wait for a thread that never runs a message loop.
            var factory = Win32.ShellItemFromParsingName<IShellItemImageFactory>(parsingName);
            try
            {
                int hr = factory.GetImage(new SIZE(size, size), SIIGBF_ICONONLY | SIIGBF_BIGGERSIZEOK, out nint hbm);
                if (hr != 0 || hbm == 0) hr = factory.GetImage(new SIZE(size, size), SIIGBF_ICONONLY, out hbm);
                if (hr != 0 || hbm == 0) return null;
                try { return FromHBitmap(hbm); }
                finally { Win32.DeleteObject(hbm); }
            }
            finally { Marshal.ReleaseComObject(factory); }
        }
        catch (Exception ex)
        {
            Log.Warn($"icon load failed for '{parsingName}': {ex.Message}");
            return null;
        }
    }

    private static Bitmap FromHBitmap(nint hbm)
    {
        if (Win32.GetObjectW(hbm, sizeof(DIBSECTION), out DIBSECTION ds) == 0) throw new InvalidOperationException("GetObject failed.");
        int w = ds.dsBmih.biWidth, h = Math.Abs(ds.dsBmih.biHeight);
        byte* src = (byte*)ds.dsBm.bmBits;
        var straight = new Bitmap(w, h, PixelFormat.Format32bppArgb);
        var area = new Rectangle(0, 0, w, h);
        BitmapData bd = straight.LockBits(area, ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
        try
        {
            for (int y = 0; y < h; y++)
            {
                int sourceRow = ds.dsBmih.biHeight < 0 ? y : h - 1 - y; // normalize bottom-up DIBs
                Buffer.MemoryCopy(src + sourceRow * w * 4, (byte*)bd.Scan0 + y * bd.Stride, (nuint)(w * 4), (nuint)(w * 4));
            }
        }
        finally { straight.UnlockBits(bd); }

        Imaging.FixAlphaIfUnused(straight);
        var result = straight.Clone(area, PixelFormat.Format32bppPArgb);
        straight.Dispose();
        return result;
    }

    /// <summary>
    /// The icon a window shows for itself, the one Alt+Tab and the taskbar use: asked from the window first and from
    /// its window class second. Preferred over the exe's icon for a running app that is not pinned: an Electron app,
    /// or anything that sets its icon at run time, shows its real face here and only a generic one on its exe.
    /// The icon belongs to the window and is never destroyed here.
    /// </summary>
    public static Bitmap? FromWindow(nint hwnd, int size = 256)
    {
        nint icon = WindowIcon(hwnd);
        if (icon == 0) return null;
        try
        {
            var straight = new Bitmap(size, size, PixelFormat.Format32bppArgb);
            try
            {
                using Graphics g = Graphics.FromImage(straight);
                nint hdc = g.GetHdc();
                try
                {
                    // A fresh 32-bpp bitmap is all transparent zeros, so drawing with DI_NORMAL leaves the icon's own
                    // colours and alpha in the pixels, scaled to the size asked for.
                    if (!Win32.DrawIconEx(hdc, 0, 0, icon, size, size, 0, 0, Win32.DI_NORMAL)) return null;
                }
                finally { g.ReleaseHdc(hdc); }
                Imaging.FixAlphaIfUnused(straight);
                return straight.Clone(new Rectangle(0, 0, size, size), PixelFormat.Format32bppPArgb);
            }
            finally { straight.Dispose(); }
        }
        catch (Exception ex)
        {
            Log.Warn($"window icon failed for {hwnd}: {ex.Message}");
            return null;
        }
    }

    /// <summary>Only the big icon is asked for: a small one scaled up to the tile would be a blur.</summary>
    private static nint WindowIcon(nint hwnd)
    {
        // A hung window must not hold the dock: the question is dropped after a few dozen milliseconds.
        Win32.SendMessageTimeoutW(hwnd, Win32.WM_GETICON, (nint)Win32.ICON_BIG, 0, Win32.SMTO_ABORTIFHUNG, 60, out nint icon);
        if (icon != 0) return icon;
        icon = Win32.GetClassLongPtrW(hwnd, Win32.GCLP_HICON);
        return icon != 0 ? icon : Win32.GetClassLongPtrW(hwnd, Win32.GCLP_HICONSM);
    }
}
