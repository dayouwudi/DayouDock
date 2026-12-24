using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using DayouDock.Dock;
using DayouDock.Native;
using DayouDock.Platform;

namespace DayouDock;

/// <summary>
/// Development aids that talk to a running DayouDock: request a picture of its surface, or feed it
/// synthetic mouse messages. Both only use ordinary window messages, so the dock needs no extra
/// permissions and gains nothing an outside process could abuse at runtime.
/// </summary>
internal static class Diagnostics
{
    public static int Snapshot(string prefix, bool picker = false, string windowTitle = "DayouDock")
    {
        nint hwnd = Win32.FindWindowW(Win32.DockWindowClass, picker ? "DayouDock.Picker" : windowTitle);
        if (hwnd == 0) return Fail($"{(picker ? "The app sheet" : windowTitle)} is not showing.");
        return RequestPicture(hwnd, Path.GetFullPath(prefix)) ? 0 : Fail("the running DayouDock did not answer.");
    }

    /// <summary>Asks the files sheet for a picture of its surface; blocks until it has. Never throws.</summary>
    public static int FilesSnapshot(string prefix)
    {
        nint hwnd = Win32.FindWindowW(Win32.DockWindowClass, "DayouDock.Files");
        if (hwnd == 0) return Fail("The files sheet is not showing.");
        return RequestPicture(hwnd, Path.GetFullPath(prefix), 7) ? 0 : Fail("the files sheet did not answer.");
    }

    /// <summary>Asks a DayouDock window to save a picture of its surface; blocks until it has. Never throws.</summary>
    private static bool RequestPicture(nint hwnd, string prefix, nint kind = 1)
    {
        nint text = 0;
        try
        {
            text = Marshal.StringToHGlobalUni(prefix);
            var data = new COPYDATASTRUCT { dwData = kind, cbData = (prefix.Length + 1) * 2, lpData = text };
            return Win32.SendMessageTimeoutW(hwnd, WM.COPYDATA, 0, ref data, Win32.SMTO_NORMAL, 15000, out _) != 0;
        }
        catch (Exception ex)
        {
            return Fail($"picture request failed: {ex.GetType().Name}: {ex.Message}") == 0;
        }
        finally { if (text != 0) Marshal.FreeHGlobal(text); }
    }

    /// <summary>
    /// Actions for the dock: move:x,y  down:x,y  up:x,y  rclick:x,y  leave  wait:ms  picker (open the add-apps sheet)
    /// more (open the more-apps sheet)  running (open the sheet of the running apps behind the overflow entry)
    /// zorder (print the visible top-level windows, front first).
    /// clocktick (what the minute brings the cards on our desktop, now, said in the log)  clockpaint (the same, painted
    /// even where a window covers them)  zone:<time zone> (add a zone to the world clock or take it out, as the menu does)
    /// place:clock | place:calendar (a card back to its default place, as its menu does)
    /// The mouse actions go to the calendar card when their verb starts with "k" (kmove, kclick, kleave).
    /// The same mouse actions go to the sheet instead when their verb starts with "p" (pmove, pdown, pup, prclick, pleave),
    /// plus pwheel:delta, and to our own desktop when it starts with "d" (dclick, drclick; screen coordinates).
    /// ptype:sap (what the adding sheet's search field says)  pletter:Q (a letter of its index to go to).
    /// files (open the files sheet)  fsnap:prefix (a picture of it)  fkey:down|up|enter|esc (a key of its list)
    /// ftype:sap (what its search field says); the mouse actions go to it when their verb starts with "f" (fmove, fdown,
    /// fup, frclick, fleave, fwheel:delta). Coordinates are window pixels unless said otherwise.
    /// </summary>
    public static int Poke(string[] actions)
    {
        nint hwnd = Win32.FindWindowW(Win32.DockWindowClass, "DayouDock");
        if (hwnd == 0 && !actions.Contains("zorder")) return Fail("DayouDock is not running.");
        foreach (string action in actions)
        {
            int colon = action.IndexOf(':');
            string verb = colon < 0 ? action : action[..colon];
            string argument = colon < 0 ? "" : action[(colon + 1)..];
            string[] parts = argument.Split(',');
            int x = parts.Length > 0 && int.TryParse(parts[0], out int px) ? px : 0;
            int y = parts.Length > 1 && int.TryParse(parts[1], out int py) ? py : 0;
            nint lParam = (nint)(uint)(ushort)x | ((nint)(uint)(ushort)y << 16);
            if (verb == "zorder")
            {
                // Front to back. Where a window of ours sits in this list is what the desktop tests check.
                Win32.EnumWindows((window, _) =>
                {
                    if (!Win32.IsWindowVisible(window)) return true;
                    var name = new StringBuilder(128);
                    Win32.GetClassNameW(window, name, name.Capacity);
                    var title = new StringBuilder(128);
                    Win32.GetWindowTextW(window, title, title.Capacity);
                    Win32.GetWindowRect(window, out RECT rect);
                    Console.WriteLine($"{window:X8}  {name,-40} {rect.Right - rect.Left,5}x{rect.Bottom - rect.Top,-5} at {rect.Left},{rect.Top}  \"{title}\"");
                    return true;
                }, 0);
                continue;
            }
            if (verb == "picker") { Win32.PostMessageW(hwnd, WM_APP.ShowPicker, 0, 0); continue; }
            if (verb == "more") { Win32.PostMessageW(hwnd, WM_APP.ShowPicker, (nint)SheetMode.More, 0); continue; }
            if (verb == "running") { Win32.PostMessageW(hwnd, WM_APP.ShowPicker, (nint)SheetMode.Running, 0); continue; }
            if (verb == "files") { Win32.PostMessageW(hwnd, WM_APP.ShowFiles, 0, 0); continue; }
            if (verb is "fsnap" or "fkey" or "ftype")
            {
                // Addressed to the files sheet (which must be up): a picture of it ("fsnap:prefix"), a key of its list as if
                // pressed ("fkey:down", "fkey:enter", "fkey:esc") or what its search field is to say ("ftype:sap").
                nint files = Win32.FindWindowW(Win32.DockWindowClass, "DayouDock.Files");
                if (files == 0) return Fail("the files sheet is not up.");
                if (verb == "fsnap") { if (!RequestPicture(files, Path.GetFullPath(argument), 7)) return Fail("the files sheet did not answer."); continue; }
                nint text = Marshal.StringToHGlobalUni(argument);
                try
                {
                    var data = new COPYDATASTRUCT { dwData = verb == "fkey" ? 8 : 9, cbData = (argument.Length + 1) * 2, lpData = text };
                    Win32.SendMessageTimeoutW(files, WM.COPYDATA, 0, ref data, Win32.SMTO_NORMAL, 5000, out _);
                }
                finally { Marshal.FreeHGlobal(text); }
                continue;
            }
            if (verb == "items")
            {
                // Every icon on the dock and every application window, with the keys they went by, into the dock's log.
                Win32.PostMessageW(hwnd, WM_APP.ListItems, 0, 0);
                continue;
            }
            if (verb is "clocktick" or "clockpaint")
            {
                // The minute of the cards on our desktop, now; "clockpaint" paints even where a window covers them.
                Win32.PostMessageW(hwnd, WM_APP.WidgetTick, verb == "clockpaint" ? 1 : 0, 0);
                continue;
            }
            if (verb == "zone")
            {
                // Adds a time zone to the world clock or takes it out, as choosing it in the menu does ("zone:Tokyo Standard Time").
                nint text = Marshal.StringToHGlobalUni(argument);
                try
                {
                    var data = new COPYDATASTRUCT { dwData = 2, cbData = (argument.Length + 1) * 2, lpData = text };
                    Win32.SendMessageTimeoutW(hwnd, WM.COPYDATA, 0, ref data, Win32.SMTO_NORMAL, 5000, out _);
                }
                finally { Marshal.FreeHGlobal(text); }
                continue;
            }
            if (verb is "ptype" or "pletter")
            {
                // What the adding sheet is to look for in its search field ("ptype:sap"), or a letter of its index to go to ("pletter:Q").
                nint text = Marshal.StringToHGlobalUni(argument);
                try
                {
                    var data = new COPYDATASTRUCT { dwData = verb == "ptype" ? 5 : 6, cbData = (argument.Length + 1) * 2, lpData = text };
                    Win32.SendMessageTimeoutW(hwnd, WM.COPYDATA, 0, ref data, Win32.SMTO_NORMAL, 5000, out _);
                }
                finally { Marshal.FreeHGlobal(text); }
                continue;
            }
            if (verb == "place")
            {
                // A card back to the top right of the screen, as its menu's "放回默认位置" does ("place:clock", "place:calendar").
                Win32.PostMessageW(hwnd, WM_APP.CardHome, argument == "calendar" ? 1 : 0, 0);
                continue;
            }
            if (verb is "kmove" or "kclick" or "kleave")
            {
                // The mouse actions, addressed to the calendar card (which must be showing).
                nint card = Win32.FindWindowW(Win32.DockWindowClass, "DayouDock.Calendar");
                if (card == 0) return Fail("the calendar is not showing.");
                PostMouse(card, verb[1..] == "click" ? "down" : verb[1..], x, y, lParam);
                if (verb == "kclick") PostMouse(card, "up", x, y, lParam);
                continue;
            }
            if (verb == "psnap")
            {
                // Picture of the sheet, taken before the next action runs (so the sequence is not split by process start-up).
                nint sheetForPicture = Win32.FindWindowW(Win32.DockWindowClass, "DayouDock.Picker");
                if (sheetForPicture == 0 || !RequestPicture(sheetForPicture, Path.GetFullPath(argument))) return Fail("the add-apps sheet did not answer.");
                continue;
            }
            if (verb == "pwheel")
            {
                nint sheetForWheel = Win32.FindWindowW(Win32.DockWindowClass, "DayouDock.Picker");
                if (sheetForWheel == 0) return Fail("the add-apps sheet is not open.");
                short delta = short.TryParse(argument, out short d) ? d : (short)0;
                Win32.PostMessageW(sheetForWheel, WM.MOUSEWHEEL, 0, (nint)(ushort)delta << 16);
                continue;
            }
            if (verb is "pmove" or "pdown" or "pup" or "prclick" or "pleave")
            {
                // The same mouse action, addressed to the sheet (which must be open).
                nint sheet = Win32.FindWindowW(Win32.DockWindowClass, "DayouDock.Picker");
                if (sheet == 0) return Fail("the add-apps sheet is not open.");
                PostMouse(sheet, verb[1..], x, y, lParam);
                continue;
            }
            if (verb is "fmove" or "fdown" or "fup" or "frclick" or "fleave" or "fwheel")
            {
                // The same mouse action, addressed to the files sheet (which must be up).
                nint files = Win32.FindWindowW(Win32.DockWindowClass, "DayouDock.Files");
                if (files == 0) return Fail("the files sheet is not up.");
                if (verb == "fwheel")
                {
                    short delta = short.TryParse(argument, out short d) ? d : (short)0;
                    Win32.PostMessageW(files, WM.MOUSEWHEEL, 0, (nint)(ushort)delta << 16);
                }
                else PostMouse(files, verb[1..], x, y, lParam);
                continue;
            }
            if (verb is "dclick" or "drclick")
            {
                // A click on our own desktop (which must be showing), in screen coordinates.
                nint desktop = Win32.FindWindowW(DesktopWindow.ClassName, null);
                if (desktop == 0) return Fail("our own desktop is not showing.");
                PostMouse(desktop, verb[1..], x, y, lParam);
                continue;
            }
            switch (verb)
            {
                case "move": Win32.PostMessageW(hwnd, WM.MOUSEMOVE, 0, lParam); break;
                case "down": Win32.PostMessageW(hwnd, WM.LBUTTONDOWN, 1, lParam); break;
                case "up": Win32.PostMessageW(hwnd, WM.LBUTTONUP, 0, lParam); break;
                case "rclick": Win32.PostMessageW(hwnd, WM.RBUTTONUP, 0, lParam); break;
                case "leave": Win32.PostMessageW(hwnd, WM.MOUSELEAVE, 0, 0); break;
                case "esc": PostKey(hwnd, 0x1B); break;
                // A key press for a menu the dock has up (decimal or 0x-hex virtual key code): 0x28 down, 0x0D enter, 0x1B escape.
                case "key" when argument.StartsWith("0x", StringComparison.OrdinalIgnoreCase) && int.TryParse(argument[2..], NumberStyles.HexNumber, null, out int hex):
                    PostKey(hwnd, hex); break;
                case "key" when int.TryParse(argument, out int key): PostKey(hwnd, key); break;
                case "wait": Thread.Sleep(int.TryParse(argument, out int ms) ? Math.Clamp(ms, 0, 60000) : 0); break;
                default: return Fail($"unknown action '{action}'.");
            }
        }
        return 0;
    }

    private static void PostKey(nint window, int virtualKey)
    {
        Win32.PostMessageW(window, WM.KEYDOWN, (nint)virtualKey, 0);
        Win32.PostMessageW(window, WM.KEYUP, (nint)virtualKey, 0);
    }

    private static void PostMouse(nint window, string verb, int x, int y, nint lParam)
    {
        switch (verb)
        {
            case "move": Win32.PostMessageW(window, WM.MOUSEMOVE, 0, lParam); break;
            case "down": Win32.PostMessageW(window, WM.LBUTTONDOWN, 1, lParam); break;
            case "up": Win32.PostMessageW(window, WM.LBUTTONUP, 0, lParam); break;
            case "rclick": Win32.PostMessageW(window, WM.RBUTTONUP, 0, lParam); break;
            case "leave": Win32.PostMessageW(window, WM.MOUSELEAVE, 0, 0); break;
        }
    }

    private static int Fail(string message)
    {
        try { File.AppendAllText(Path.Combine(Path.GetTempPath(), "glassdock-diagnostics.log"), $"{DateTime.Now:HH:mm:ss} {message}{Environment.NewLine}"); } catch { }
        Console.Error.WriteLine(message);
        return 2;
    }
}
