using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using DayouDock.Config;
using DayouDock.Native;

namespace DayouDock.Platform;

/// <summary>Notification-area icon plus the one-time balloon tip. Left click reveals the dock, right click opens the menu.</summary>
internal sealed class TrayIcon : IDisposable
{
    private readonly nint _hwnd;
    private readonly uint _message;
    private readonly nint _icon;

    public TrayIcon(nint hwnd, uint callbackMessage, string tip)
    {
        _hwnd = hwnd;
        _message = callbackMessage;
        int size = Win32.GetSystemMetrics(Win32.SM_CXSMICON);
        using var bitmap = DrawGlyph(Math.Max(16, size));
        _icon = bitmap.GetHicon();
        Add(tip);
    }

    private NOTIFYICONDATA Data()
    {
        var data = new NOTIFYICONDATA
        {
            cbSize = (uint)System.Runtime.InteropServices.Marshal.SizeOf<NOTIFYICONDATA>(),
            hWnd = _hwnd,
            uID = 1,
            uCallbackMessage = _message,
            hIcon = _icon,
            szTip = "DayouDock",
            szInfo = "",
            szInfoTitle = "",
        };
        return data;
    }

    private void Add(string tip)
    {
        var data = Data();
        data.uFlags = Win32.NIF_MESSAGE | Win32.NIF_ICON | Win32.NIF_TIP | Win32.NIF_SHOWTIP;
        data.szTip = tip.Length > 120 ? tip[..120] : tip;
        Win32.Shell_NotifyIconW(Win32.NIM_ADD, ref data);
        data.uFlags = 0;
        data.uTimeoutOrVersion = Win32.NOTIFYICON_VERSION_4;
        Win32.Shell_NotifyIconW(Win32.NIM_SETVERSION, ref data);
    }

    /// <summary>Explorer restarted and the tray was recreated: register again.</summary>
    public void Readd(string tip) => Add(tip);

    public void ShowBalloon(string title, string text)
    {
        var data = Data();
        data.uFlags = Win32.NIF_INFO;
        data.szInfoTitle = title;
        data.szInfo = text;
        data.dwInfoFlags = Win32.NIIF_INFO | Win32.NIIF_RESPECT_QUIET_TIME;
        Win32.Shell_NotifyIconW(Win32.NIM_MODIFY, ref data);
    }

    /// <summary>A rounded glass tile with a small dock bar inside, drawn four times as large as asked.</summary>
    internal static Bitmap DrawGlyph(int size)
    {
        var bitmap = new Bitmap(size * 4, size * 4, PixelFormat.Format32bppPArgb);
        using var g = Graphics.FromImage(bitmap);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        float s = bitmap.Width;
        using var tile = Rendering.Imaging.Squircle(new RectangleF(s * 0.04f, s * 0.04f, s * 0.92f, s * 0.92f), 5f);
        using var gradient = new LinearGradientBrush(new RectangleF(0, 0, s, s), Color.FromArgb(255, 118, 196, 255), Color.FromArgb(255, 64, 112, 230), LinearGradientMode.Vertical);
        g.FillPath(gradient, tile);
        using var bar = Rendering.Imaging.RoundedRect(new RectangleF(s * 0.17f, s * 0.47f, s * 0.66f, s * 0.27f), s * 0.1f);
        using var glass = new SolidBrush(Color.FromArgb(150, 255, 255, 255));
        g.FillPath(glass, bar);
        using var dot = new SolidBrush(Color.White);
        for (int i = 0; i < 3; i++)
            g.FillEllipse(dot, s * (0.31f + i * 0.17f) - s * 0.045f, s * 0.575f, s * 0.09f, s * 0.09f);
        return bitmap;
    }

    public void Dispose()
    {
        var data = Data();
        data.uFlags = 0;
        Win32.Shell_NotifyIconW(Win32.NIM_DELETE, ref data);
        Win32.DestroyIcon(_icon);
    }
}
