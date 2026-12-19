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
}
