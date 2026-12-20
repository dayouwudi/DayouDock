using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;
using DayouDock.Native;

namespace DayouDock.Widgets;

/// <summary>
/// The box a to-do is typed in: a small window of its own with the plain Windows edit control, shown over the line
/// it belongs to on the card. The card cannot hold the control itself (a layered window is one picture), and the
/// control is what makes typing, pasting, undo and a Chinese input method work as they do everywhere else in Windows.
/// It is the one window of DayouDock that takes the keyboard focus, and only because the user clicked into it; as
/// soon as the focus goes elsewhere the box goes too.
/// </summary>
internal sealed unsafe class TodoEdit : IDisposable
{
    private const string ClassName = "DayouDock.Edit";

    private static readonly WndProcDelegate s_wndProc = WindowProc;   // rooted: the window class holds a raw pointer to it
    private static nint s_instance;
    private static bool s_registered;

    private readonly WndProcDelegate _editProc;   // rooted: the edit control calls it
    private GCHandle _self;
    private nint _window, _edit, _editProcBefore;   // _editProcBefore: what the edit control had before it was given ours
    private nint _brush, _borderBrush, _font;
    private nint _card;                           // the card's window: the box lies right above it
    private Size _size;
    private Color _text, _back;
    private bool _disposed;

    /// <summary>The user pressed Enter: the text is a to-do now.</summary>
    public event Action<string>? Committed;
    /// <summary>The box went: the focus went elsewhere, or Escape was pressed.</summary>
    public event Action? Closed;

    public nint Handle => _window;
    public nint EditHandle => _edit;
    public bool Visible { get; private set; }

    public TodoEdit() => _editProc = EditProc;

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

    /// <summary>
    /// Shows the box over <paramref name="bounds"/> (screen pixels) and gives it the focus; <paramref name="air"/> is
    /// the room left free on both sides of the text. The card's window (<paramref name="card"/>) goes below it. Called
    /// when the user clicked into the box's line on the card, which is what lets this process take the focus.
    /// </summary>
    public void Show(Rectangle bounds, nint card, Font font, Color text, Color back, Color border, float cornerRadius, int air)
    {
        EnsureCreated();
        _card = card;
        _text = text;
        _back = back;
        Recolour(back, border);
        if (_font != 0) Win32.DeleteObject(_font);
        _font = font.ToHfont();
        Win32.SendMessageW(_edit, Win32.WM_SETFONT, _font, 1);
        Win32.SendMessageW(_edit, Win32.EM_SETMARGINS, 3, air | (air << 16));
        _size = bounds.Size;
        Win32.SetWindowPos(_window, 0, bounds.X, bounds.Y, bounds.Width, bounds.Height, Win32.SWP_NOZORDER | Win32.SWP_NOACTIVATE);
        // Rounded corners: what lies outside the region is not part of the window. From here on the region belongs to Windows.
        int diameter = Math.Max(1, (int)MathF.Round(2 * cornerRadius));
        Win32.SetWindowRgn(_window, Win32.CreateRoundRectRgn(0, 0, bounds.Width + 1, bounds.Height + 1, diameter, diameter), true);
        Win32.MoveWindow(_edit, 1, 1, bounds.Width - 2, bounds.Height - 2, true);
        Win32.ShowWindow(_window, Win32.SW_SHOWNOACTIVATE);
        Follow();
        Win32.SetForegroundWindow(_window);
        if (Win32.GetForegroundWindow() != _window) Win32.SetActiveWindow(_window);
        Win32.SetFocus(_edit);
        Visible = true;
        Log.Info($"to-do list: the box to type in opened at {bounds}; in front: {Win32.GetForegroundWindow() == _window}");
    }

    /// <summary>
    /// Puts the box right above the card's window, where it was before the card moved in the order of windows. Both
    /// stay below the other windows: the box is inserted under whatever window was above the card, not raised.
    /// </summary>
    public void Follow()
    {
        if (_window == 0 || _card == 0) return;
        nint above = Win32.GetWindow(_card, Win32.GW_HWNDPREV);
        if (above == _window) return;
        Win32.SetWindowPos(_window, above != 0 ? above : Win32.HWND_TOP, 0, 0, 0, 0, Win32.SWP_NOMOVE | Win32.SWP_NOSIZE | Win32.SWP_NOACTIVATE);
    }

    public void Hide(bool saySo)
    {
        if (!Visible) return;
        Win32.ShowWindow(_window, Win32.SW_HIDE);
        Visible = false;
        if (saySo) Closed?.Invoke();
    }

    private void Recolour(Color back, Color border)
    {
        if (_brush != 0) Win32.DeleteObject(_brush);
        if (_borderBrush != 0) Win32.DeleteObject(_borderBrush);
        _brush = Win32.CreateSolidBrush(Win32.ColorRef(back));
        _borderBrush = Win32.CreateSolidBrush(Win32.ColorRef(border));
        if (_window != 0) Win32.InvalidateRect(_window, 0, true);
    }

    private void EnsureCreated()
    {
        if (_window != 0) return;
        EnsureRegistered();
        _self = GCHandle.Alloc(this);
        _window = Win32.CreateWindowExW(Win32.WS_EX_TOOLWINDOW, ClassName, ClassName, Win32.WS_POPUP | Win32.WS_CLIPCHILDREN,
            0, 0, 10, 10, 0, 0, s_instance, GCHandle.ToIntPtr(_self));
        if (_window == 0)
        {
            int error = Marshal.GetLastWin32Error();
            _self.Free();
            throw new System.ComponentModel.Win32Exception(error, "CreateWindowExW failed.");
        }
        Win32.SetWindowTextW(_window, ClassName);   // the name tools tell the box by
        // One line, scrolling sideways when it grows too long.
        _edit = Win32.CreateWindowExW(0, "EDIT", "", Win32.WS_CHILD | Win32.WS_VISIBLE | 0x0080 /* ES_AUTOHSCROLL */,
            0, 0, 10, 10, _window, 0, s_instance, 0);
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

    /// <summary>Enter: the text becomes a to-do and the box stays for the next. Nothing typed: the box goes.</summary>
    private void Commit()
    {
        string text = Text;
        if (string.IsNullOrWhiteSpace(text)) { Hide(true); return; }
        Text = "";
        Committed?.Invoke(text);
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
            case WM.ACTIVATE when (uint)wParam == 0u:
                // The focus went elsewhere: the box has done its job for now. What was typed stays for next time.
                Hide(true);
                return 0;
            case WM.SIZE when (uint)wParam == 1u:   // minimized (by "show the desktop", say)
                Hide(true);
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
        }
        finally { Win32.EndPaint(_window, ref paint); }
    }

    /// <summary>What the edit control does not do by itself outside a dialog: Enter, Escape and the Ctrl shortcuts.</summary>
    private nint EditProc(nint hwnd, uint msg, nint wParam, nint lParam)
    {
        switch (msg)
        {
            case WM.KEYDOWN when wParam == Win32.VK_RETURN:
                Commit();
                return 0;
            case WM.KEYDOWN when wParam == Win32.VK_ESCAPE:
                Text = "";
                Hide(true);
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
        }
        return Win32.CallWindowProcW(_editProcBefore, hwnd, msg, wParam, lParam);
    }

    private static TodoEdit? GetSelf(nint hwnd)
    {
        nint p = Win32.GetWindowLongPtrW(hwnd, Win32.GWLP_USERDATA);
        return p == 0 ? null : (TodoEdit?)GCHandle.FromIntPtr(p).Target;
    }

    private static nint WindowProc(nint hwnd, uint msg, nint wParam, nint lParam)
    {
        var self = GetSelf(hwnd);
        if (self is null)
        {
            if (msg != WM.NCCREATE) return Win32.DefWindowProcW(hwnd, msg, wParam, lParam);
            // lpCreateParams is the first field of CREATESTRUCT; read it by offset so trimming needs no field metadata.
            nint handle = Marshal.ReadIntPtr(lParam);
            var box = (TodoEdit)GCHandle.FromIntPtr(handle).Target!;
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
