using System.Runtime.InteropServices;

namespace DayouDock.Native;

/// <summary>What the to-do list's input box and the search field of the app sheet need beyond the rest of the handful (see Widgets.TodoEdit, Dock.SearchBox).</summary>
internal static partial class Win32
{
    public const int WS_CHILD = 0x40000000, WS_CLIPCHILDREN = 0x02000000;
    public const int MA_ACTIVATE = 1;
    public const int GWL_WNDPROC = -4;
    public const int VK_RETURN = 0x0D, VK_ESCAPE = 0x1B, VK_CONTROL = 0x11;
    public const uint WM_CTLCOLOREDIT = 0x0133, WM_SETFONT = 0x0030, WM_CUT = 0x0300, WM_COPY = 0x0301, WM_PASTE = 0x0302, WM_UNDO = 0x0304;
    public const uint EM_SETSEL = 0x00B1, EM_SETMARGINS = 0x00D3, EN_CHANGE = 0x0300;

    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    internal static extern nint CallWindowProcW(nint previous, nint hwnd, uint msg, nint wParam, nint lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    internal static extern nint SendMessageW(nint hwnd, uint msg, nint wParam, nint lParam);

    [DllImport("user32.dll", ExactSpelling = true)]
    internal static extern nint SetFocus(nint hwnd);

    [DllImport("user32.dll", ExactSpelling = true)]
    internal static extern nint GetFocus();

    [DllImport("user32.dll", ExactSpelling = true)]
    internal static extern bool MoveWindow(nint hwnd, int x, int y, int width, int height, bool repaint);

    [DllImport("user32.dll", ExactSpelling = true)]
    internal static extern int FillRect(nint hdc, ref RECT rect, nint brush);

    [DllImport("gdi32.dll", ExactSpelling = true)]
    internal static extern nint CreateSolidBrush(int colour);

    [DllImport("gdi32.dll", ExactSpelling = true)]
    internal static extern int SetBkColor(nint hdc, int colour);

    [DllImport("gdi32.dll", ExactSpelling = true)]
    internal static extern int SetTextColor(nint hdc, int colour);

    /// <summary>A colour as GDI wants it: red in the high byte.</summary>
    internal static int ColorRef(System.Drawing.Color colour) => colour.R << 16 | colour.G << 8 | colour.B;

    /// <summary>
    /// Windows' own comparing of two texts for a language: 1, 2 or 3 (before, the same, after), 0 when it could not.
    /// The dock carries no sorting tables of its own, so this is where the order of Chinese names comes from.
    /// </summary>
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    internal static extern int CompareStringEx(string localeName, uint flags, string a, int aLength, string b, int bLength, nint version, nint reserved, nint parameter);
}
