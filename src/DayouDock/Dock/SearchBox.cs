using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using System.Text;
using DayouDock.Native;

namespace DayouDock.Dock;

/// <summary>Colours of the search field: the text typed in it, its fill, its edge, and what is only said (the hint, the magnifier).</summary>
internal readonly record struct SearchColours(Color Text, Color Back, Color Border, Color Quiet);

/// <summary>
/// The field the app list is looked through: a small window of its own with the plain Windows edit control, shown
/// over the header of the "add apps" sheet (a layered window is one picture and cannot hold the control). It is what
/// makes typing, pasting and a Chinese input method work as everywhere else in Windows. Like the to-do list's box it
/// takes the keyboard focus only because the user clicked into it; unlike that one it stays as long as the sheet is
/// up, and says what is looked for. The sheet itself draws the same field under it, so that a fade or a picture shows it too.
/// </summary>
internal sealed unsafe class SearchBox : IDisposable
{
    private const string ClassName = "DayouDock.Search";

    private static readonly WndProcDelegate s_wndProc = WindowProc;   // rooted: the window class holds a raw pointer to it
    private static nint s_instance;
    private static bool s_registered;

    private readonly WndProcDelegate _editProc;   // rooted: the edit control calls it
    private GCHandle _self;
    private nint _window, _edit, _editProcBefore;   // _editProcBefore: what the edit control had before it was given ours
    private nint _brush, _borderBrush, _font;
    private nint _sheet;                          // the sheet's window: the field lies right above it
    private Size _size;
    private float _dpi = 1f;
    private int _glyphW, _padRight;               // pixels: where the magnifier is, and the room kept on the right
    private Color _text, _back, _border, _quiet;
    private Font? _quietFont;
    private string _placeholder = "";
    private bool _focused, _disposed;

    /// <summary>The text changed: typed, pasted or cleared.</summary>
    public event Action? Changed;
    /// <summary>Enter was pressed: what is looked for is taken.</summary>
    public event Action? Enter;
    /// <summary>Escape was pressed with nothing to clear.</summary>
    public event Action? Escape;
    /// <summary>The pointer moved over the field, or left it: the sheet it lies on wants to know, it closes when the pointer is elsewhere.</summary>
    public event Action? PointerOver, PointerLeft;
    /// <summary>The wheel turned over the field: the list behind it is to scroll.</summary>
    public event Action<int>? Wheel;
    /// <summary>Up (-1) or Down (+1) was pressed: the list behind the field is to move its highlight. Only sheets that asked for it wire this.</summary>
    public event Action<int>? Arrow;
    /// <summary>The keyboard focus went elsewhere.</summary>
    public event Action? FocusLeft;

    public nint Handle => _window;
    public bool Visible { get; private set; }
    public bool Focused => _focused;
    private bool _withMagnifier = true;

    public SearchBox() => _editProc = EditProc;

    public string Text
    {
        get
        {
            if (_edit == 0) return "";
            var text = new StringBuilder(1024);
            Win32.GetWindowTextW(_edit, text, text.Capacity);
            return text.ToString();
        }
        set { if (_edit != 0) Win32.SetWindowTextW(_edit, value); }
    }

    /// <summary>What the field says while nothing is looked for.</summary>
    public string Placeholder
    {
        get => _placeholder;
        set { _placeholder = value; if (_window != 0) Win32.InvalidateRect(_window, 0, true); }
    }

    /// <summary>Shows the field over <paramref name="bounds"/> (screen pixels), right above the sheet's window in the order of windows.</summary>
    public void Show(Rectangle bounds, nint sheet, Font font, Font quietFont, SearchColours colours, float cornerRadiusDip, float dpi, bool withMagnifier = true)
    {
        EnsureCreated();
        _sheet = sheet;
        _dpi = dpi;
        _withMagnifier = withMagnifier;
        _text = colours.Text;
        _back = colours.Back;
        _border = colours.Border;
        _quiet = colours.Quiet;
        _quietFont = quietFont;
        Recolour();
        if (_font != 0) Win32.DeleteObject(_font);
        _font = font.ToHfont();
        Win32.SendMessageW(_edit, Win32.WM_SETFONT, _font, 1);
        Win32.SendMessageW(_edit, Win32.EM_SETMARGINS, 3, 0);
        _size = bounds.Size;
        _glyphW = (int)MathF.Round((withMagnifier ? 30 : 12) * dpi);
        _padRight = (int)MathF.Round(10 * dpi);
        Win32.SetWindowPos(_window, Win32.HWND_TOPMOST, bounds.X, bounds.Y, bounds.Width, bounds.Height, Win32.SWP_NOACTIVATE);
        // Rounded corners: what lies outside the region is not part of the window. From here on the region belongs to Windows.
        int diameter = Math.Max(1, (int)MathF.Round(2 * cornerRadiusDip * dpi));
        Win32.SetWindowRgn(_window, Win32.CreateRoundRectRgn(0, 0, bounds.Width + 1, bounds.Height + 1, diameter, diameter), true);
        Win32.MoveWindow(_edit, _glyphW, 1, Math.Max(1, bounds.Width - _glyphW - _padRight), Math.Max(1, bounds.Height - 2), false);
        Win32.ShowWindow(_window, Win32.SW_SHOWNOACTIVATE);
        Visible = true;
        UpdateEdit();
        Follow();
    }

    /// <summary>Puts the field right above the sheet's window in the order of windows, where it was before anything else came there.</summary>
    public void Follow()
    {
        if (_window == 0 || _sheet == 0) return;
        nint above = Win32.GetWindow(_sheet, Win32.GW_HWNDPREV);
        if (above == _window) return;
        Win32.SetWindowPos(_window, above != 0 ? above : Win32.HWND_TOP, 0, 0, 0, 0, Win32.SWP_NOMOVE | Win32.SWP_NOSIZE | Win32.SWP_NOACTIVATE);
    }

    /// <summary>Whether the pointer is on the field now.</summary>
    public bool UnderPointer()
    {
        if (_window == 0 || !Visible || !Win32.GetCursorPos(out POINT p) || !Win32.GetWindowRect(_window, out RECT rect)) return false;
        return p.X >= rect.Left && p.X < rect.Right && p.Y >= rect.Top && p.Y < rect.Bottom;
    }

    public void Hide()
    {
        if (!Visible) return;
        Win32.ShowWindow(_window, Win32.SW_HIDE);
        Visible = false;
    }

    /// <summary>The sheet is gone: the text does not stay for the next time.</summary>
    public void Reset() => Text = "";

    /// <summary>Selects all that is in the field, so that the next thing typed replaces it.</summary>
    public void SelectAll()
    {
        if (_edit != 0) Win32.SendMessageW(_edit, Win32.EM_SETSEL, 0, -1);
    }

    /// <summary>
    /// Takes the keyboard focus for the field, as a click into it would. Only for a sheet the user just clicked to
    /// open: Windows lets the process that received the last input put a window of its own in front, and nothing
    /// else. When it is refused the field stays as it is, and a click into it does the job.
    /// </summary>
    public void TakeFocus()
    {
        if (_window == 0 || _edit == 0) return;
        bool granted = Win32.SetForegroundWindow(_window);
        bool inFront = Win32.GetForegroundWindow() == _window;
        bool attached = false;
        if (!inFront)
        {
            // The other way round, as the dock brings an app's window in front: share the input state of the
            // window that has the focus now, which Windows does allow to hand the focus on.
            nint theirsWindow = Win32.GetForegroundWindow();
            uint ours = Win32.GetCurrentThreadId();
            uint theirs = theirsWindow == 0 ? 0 : Win32.GetWindowThreadProcessId(theirsWindow, out _);
            attached = theirs != 0 && theirs != ours && Win32.AttachThreadInput(ours, theirs, true);
            try
            {
                Win32.BringWindowToTop(_window);
                granted |= Win32.SetForegroundWindow(_window);
                inFront = Win32.GetForegroundWindow() == _window;
                if (!inFront) Win32.SetActiveWindow(_window);
            }
            finally { if (attached) Win32.AttachThreadInput(ours, theirs, false); }
        }
        Win32.SetFocus(_edit);
        Log.Info($"search field: focus taken, request granted {granted}, in front {inFront}, input shared {attached}, focused {_focused}");
    }

    private void Recolour()
    {
        if (_brush != 0) Win32.DeleteObject(_brush);
        if (_borderBrush != 0) Win32.DeleteObject(_borderBrush);
        _brush = Win32.CreateSolidBrush(Win32.ColorRef(_back));
        _borderBrush = Win32.CreateSolidBrush(Win32.ColorRef(_border));
        if (_window != 0) Win32.InvalidateRect(_window, 0, true);
    }

    /// <summary>The edit shows when it has the focus or something in it; otherwise the field itself says what it is for.</summary>
    private void UpdateEdit()
    {
        if (_edit == 0 || _window == 0) return;
        Win32.ShowWindow(_edit, _focused || Text.Length > 0 ? Win32.SW_SHOWNOACTIVATE : Win32.SW_HIDE);
        Win32.InvalidateRect(_window, 0, true);
    }

    private void EnsureCreated()
    {
        if (_window != 0) return;
        EnsureRegistered();
        _self = GCHandle.Alloc(this);
        _window = Win32.CreateWindowExW(Win32.WS_EX_TOOLWINDOW | Win32.WS_EX_TOPMOST, ClassName, ClassName, Win32.WS_POPUP | Win32.WS_CLIPCHILDREN,
            0, 0, 10, 10, 0, 0, s_instance, GCHandle.ToIntPtr(_self));
        if (_window == 0)
        {
            int error = Marshal.GetLastWin32Error();
            _self.Free();
            throw new System.ComponentModel.Win32Exception(error, "CreateWindowExW failed.");
        }
        Win32.SetWindowTextW(_window, ClassName);   // the name tools tell the field by
        // One line, scrolling sideways when it grows too long.
        _edit = Win32.CreateWindowExW(0, "EDIT", "", Win32.WS_CHILD | 0x0080 /* ES_AUTOHSCROLL */, 0, 0, 10, 10, _window, 0, s_instance, 0);
        _editProcBefore = Win32.SetWindowLongPtrW(_edit, Win32.GWL_WNDPROC, Marshal.GetFunctionPointerForDelegate(_editProc));
    }

    private static void EnsureRegistered()
    {
        if (s_registered) return;
        s_instance = Win32.GetModuleHandleW(null);
        var wc = new WNDCLASSEX
        {
            cbSize = (uint)Marshal.SizeOf<WNDCLASSEX>(),
            style = 0,
            lpfnWndProc = Marshal.GetFunctionPointerForDelegate(s_wndProc),
            hInstance = s_instance,
            hCursor = Win32.LoadCursorW(0, Win32.IDC_ARROW),
            lpszClassName = ClassName,
        };
        if (Win32.RegisterClassExW(ref wc) == 0)
            throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error(), "RegisterClassEx failed.");
        s_registered = true;
    }

    private static void TrackLeave(nint window)
    {
        var track = new TRACKMOUSEEVENT { cbSize = (uint)Marshal.SizeOf<TRACKMOUSEEVENT>(), dwFlags = Win32.TME_LEAVE, hwndTrack = window };
        Win32.TrackMouseEvent(ref track);
    }

    private nint? OnMessage(uint msg, nint wParam, nint lParam)
    {
        switch (msg)
        {
            case Win32.WM_CTLCOLOREDIT:
                Win32.SetTextColor(wParam, Win32.ColorRef(_text));
                Win32.SetBkColor(wParam, Win32.ColorRef(_back));
                return _brush;
            case WM.SETFOCUS:
                if (_edit != 0) Win32.SetFocus(_edit);
                return 0;
            case WM.MOUSEACTIVATE:
                return Win32.MA_ACTIVATE;   // the one place a click may take the focus: the user asked to type here
            case WM.MOUSEMOVE:
                TrackLeave(_window);
                PointerOver?.Invoke();
                return 0;
            case WM.MOUSELEAVE:
                PointerLeft?.Invoke();
                return 0;
            case WM.MOUSEWHEEL:
                Wheel?.Invoke((short)((long)lParam >> 16));
                return 0;
            case WM.COMMAND when (uint)wParam >> 16 == Win32.EN_CHANGE:
                UpdateEdit();
                Changed?.Invoke();
                return 0;
            case WM.PAINT:
                Paint();
                return 0;
            case WM.DESTROY:
                Visible = false;
                _window = 0;
                _edit = 0;
                return 0;
        }
        return null;
    }

    private void Paint()
    {
        nint dc = Win32.BeginPaint(_window, out PAINTSTRUCT paint);
        try
        {
            var all = new RECT { Left = 0, Top = 0, Right = _size.Width, Bottom = _size.Height };
            Win32.FillRect(dc, ref all, _borderBrush);
            var inside = new RECT { Left = 1, Top = 1, Right = _size.Width - 1, Bottom = _size.Height - 1 };
            Win32.FillRect(dc, ref inside, _brush);
            using var g = Graphics.FromHdc(dc);
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            // A magnifier, at the left (the files sheet has none: its field is the whole header, and says what it is for).
            float r = 4.2f * _dpi, cx = 14 * _dpi, cy = _size.Height / 2f;
            if (_withMagnifier)
            {
                using var pen = new Pen(_quiet, MathF.Max(1.4f, 1.5f * _dpi)) { StartCap = LineCap.Round, EndCap = LineCap.Round };
                g.DrawEllipse(pen, cx - r, cy - r, 2 * r, 2 * r);
                g.DrawLine(pen, cx + r * 0.72f, cy + r * 0.72f, cx + r * 1.8f, cy + r * 1.8f);
            }
            if (!_focused && Text.Length == 0 && _placeholder.Length > 0 && _quietFont is not null)
            {
                var box = new RectangleF(_glyphW, 0, _size.Width - _glyphW - _padRight, _size.Height);
                using var format = new StringFormat { LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap, Trimming = StringTrimming.EllipsisCharacter };
                using var brush = new SolidBrush(_quiet);
                g.DrawString(_placeholder, _quietFont, brush, box, format);
            }
        }
        finally { Win32.EndPaint(_window, ref paint); }
    }

    /// <summary>What the edit control does not do by itself outside a dialog: Enter, Escape and the Ctrl shortcuts; and it tells what goes on over it.</summary>
    private nint EditProc(nint hwnd, uint msg, nint wParam, nint lParam)
    {
        switch (msg)
        {
            case WM.SETFOCUS:
                _focused = true;
                UpdateEdit();
                break;
            case WM.KILLFOCUS:
                _focused = false;
                UpdateEdit();
                FocusLeft?.Invoke();
                break;
            case WM.KEYDOWN when wParam == Win32.VK_RETURN:
                Enter?.Invoke();
                return 0;
            case WM.KEYDOWN when wParam == Win32.VK_ESCAPE:
                Escape?.Invoke();
                return 0;
            case WM.KEYDOWN when wParam == Win32.VK_UP && Arrow is not null:
                Arrow.Invoke(-1);
                return 0;
            case WM.KEYDOWN when wParam == Win32.VK_DOWN && Arrow is not null:
                Arrow.Invoke(1);
                return 0;
            case WM.CHAR when (Win32.GetKeyState(Win32.VK_CONTROL) & 0x8000) != 0:
                switch ((char)wParam)
                {
                    case '\x01': Win32.SendMessageW(hwnd, Win32.EM_SETSEL, 0, -1); return 0;   // all
                    case '\x03': Win32.SendMessageW(hwnd, Win32.WM_COPY, 0, 0); return 0;
                    case '\x16': Win32.SendMessageW(hwnd, Win32.WM_PASTE, 0, 0); return 0;
                    case '\x18': Win32.SendMessageW(hwnd, Win32.WM_CUT, 0, 0); return 0;
                    case '\x1A': Win32.SendMessageW(hwnd, Win32.WM_UNDO, 0, 0); return 0;
                }
                break;
            case WM.MOUSEMOVE:
                TrackLeave(hwnd);
                PointerOver?.Invoke();
                break;
            case WM.MOUSELEAVE:
                PointerLeft?.Invoke();
                break;
            case WM.MOUSEWHEEL:
                Wheel?.Invoke((short)((long)lParam >> 16));
                return 0;
        }
        return Win32.CallWindowProcW(_editProcBefore, hwnd, msg, wParam, lParam);
    }

    private static SearchBox? GetSelf(nint hwnd)
    {
        nint p = Win32.GetWindowLongPtrW(hwnd, Win32.GWLP_USERDATA);
        return p == 0 ? null : (SearchBox?)GCHandle.FromIntPtr(p).Target;
    }

    private static nint WindowProc(nint hwnd, uint msg, nint wParam, nint lParam)
    {
        var self = GetSelf(hwnd);
        if (self is null)
        {
            if (msg != WM.NCCREATE) return Win32.DefWindowProcW(hwnd, msg, wParam, lParam);
            // lpCreateParams is the first field of CREATESTRUCT; read it by offset so trimming needs no field metadata.
            nint handle = Marshal.ReadIntPtr(lParam);
            var box = (SearchBox)GCHandle.FromIntPtr(handle).Target!;
            box._window = hwnd;
            Win32.SetWindowLongPtrW(hwnd, Win32.GWLP_USERDATA, handle);
            return 1;
        }

        nint? result;
        try
        {
            result = self.OnMessage(msg, wParam, lParam);
        }
        catch (Exception ex)
        {
            Log.Error(ex);
            result = null;
        }
        return result ?? Win32.DefWindowProcW(hwnd, msg, wParam, lParam);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Visible = false;
        if (_window != 0 && Win32.DestroyWindow(_window)) _window = 0;
        if (_brush != 0) { Win32.DeleteObject(_brush); _brush = 0; }
        if (_borderBrush != 0) { Win32.DeleteObject(_borderBrush); _borderBrush = 0; }
        if (_font != 0) { Win32.DeleteObject(_font); _font = 0; }
        if (_self.IsAllocated) _self.Free();
    }
}
