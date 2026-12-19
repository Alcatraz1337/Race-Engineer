using System.Runtime.InteropServices;

namespace RaceEngineer.App;

/// <summary>Win32 styles for overlay windows: click-through, never activated, hidden from Alt+Tab.</summary>
internal static class ClickThrough
{
    private const int GwlExStyle = -20;
    private const int WsExTransparent = 0x20, WsExToolWindow = 0x80, WsExLayered = 0x80000, WsExNoActivate = 0x08000000;

    public static void Apply(IntPtr hwnd) =>
        SetWindowLong(hwnd, GwlExStyle, GetWindowLong(hwnd, GwlExStyle) | WsExTransparent | WsExLayered | WsExToolWindow | WsExNoActivate);

    /// <summary>Interactive = receives the mouse (to drag it); otherwise clicks fall through to the game.</summary>
    public static void SetInteractive(IntPtr hwnd, bool on)
    {
        var ex = GetWindowLong(hwnd, GwlExStyle);
        ex = on ? ex & ~(WsExTransparent | WsExNoActivate) : ex | WsExTransparent | WsExNoActivate;
        SetWindowLong(hwnd, GwlExStyle, ex);
    }

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] private static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int nIndex);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] private static extern IntPtr SetWindowLongPtr(IntPtr hWnd, int nIndex, IntPtr value);
    private static long GetWindowLong(IntPtr hWnd, int nIndex) => GetWindowLongPtr(hWnd, nIndex).ToInt64();
    private static void SetWindowLong(IntPtr hWnd, int nIndex, long value) => SetWindowLongPtr(hWnd, nIndex, new IntPtr(value));
}
