using System.Runtime.InteropServices;
using DayouDock.Dock;
using DayouDock.Native;

namespace DayouDock.Platform;

/// <summary>
/// Thin wrapper over Win32 popup menus, shared by everything of DayouDock that has a right-click menu.
/// Destroying the root also destroys its submenus.
/// </summary>
internal sealed class MenuBuilder : IDisposable
{
    private readonly nint _root = Win32.CreatePopupMenu();

    public void Item(Cmd command, string text, bool isChecked = false)
    {
        uint flags = Win32.MF_STRING | Win32.MF_BYPOSITION | (isChecked ? Win32.MF_CHECKED : 0);
        Win32.AppendMenuW(_root, flags, (nint)command, text);
    }

    public void Separator() => Win32.AppendMenuW(_root, Win32.MF_SEPARATOR, 0, null);

    /// <summary>Adds a submenu. Ownership passes to this menu, so the submenu must not be disposed separately.</summary>
    public void Submenu(string text, Action<MenuBuilder> fill)
    {
        var submenu = new MenuBuilder();
        fill(submenu);
        Win32.AppendMenuW(_root, Win32.MF_STRING | Win32.MF_POPUP | Win32.MF_BYPOSITION, submenu._root, text);
    }

    /// <summary>Shows the menu at the cursor. Returns the chosen command, or 0 when dismissed.</summary>
    public Cmd ShowAtCursor(nint hwnd)
    {
        Win32.GetCursorPos(out POINT cursor);
        return Show(hwnd, cursor.X, cursor.Y);
    }

    /// <summary>
    /// Shows the menu. The owner window is made the foreground window for the time being: that is what makes the
    /// menu close on a click anywhere else. Afterwards the window that was in front is given back its place.
    /// </summary>
    public Cmd Show(nint hwnd, int x, int y)
    {
        nint previous = Win32.GetForegroundWindow();
        Win32.SetForegroundWindow(hwnd);
        int choice = Win32.TrackPopupMenuEx(_root, Win32.TPM_RETURNCMD | Win32.TPM_RIGHTBUTTON | Win32.TPM_NONOTIFY, x, y, hwnd, 0);
        if (previous != 0 && previous != hwnd) Win32.SetForegroundWindow(previous);
        return (Cmd)choice;
    }

    public void Dispose() => Win32.DestroyMenu(_root);
}
