using System.Drawing;
using DayouDock.Native;

namespace DayouDock.Platform;

/// <summary>
/// Unofficial compositor effects (SetWindowCompositionAttribute). Used by the phase-0 probe to see
/// whether the system acrylic blur is usable on this Windows build; never required for the dock to work.
/// </summary>
internal static unsafe class AccentBackdrop
{
    public static bool TryEnable(nint hwnd, int accentState, Color tint)
    {
        var policy = new ACCENTPOLICY
        {
            AccentState = accentState,
            AccentFlags = 2,
            GradientColor = (uint)tint.A << 24 | (uint)tint.B << 16 | (uint)tint.G << 8 | (uint)tint.R,
        };
        // Locals live on the stack, so the address is stable without a fixed statement.
        ACCENTPOLICY* p = &policy;
        var data = new WINDOWCOMPOSITIONATTRIBDATA { Attrib = Win32.WCA_ACCENT_POLICY, Data = (nint)p, SizeOfData = sizeof(ACCENTPOLICY) };
        return Win32.SetWindowCompositionAttribute(hwnd, ref data);
    }
}
