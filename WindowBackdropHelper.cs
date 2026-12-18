using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Win32;

namespace WhatHaveIDone;

internal readonly record struct IntPoint(int X, int Y);

internal readonly record struct IntRect(int Left, int Top, int Right, int Bottom)
{
    public int Width => Math.Max(0, Right - Left);
    public int Height => Math.Max(0, Bottom - Top);
    public bool Contains(int x, int y) => x >= Left && x < Right && y >= Top && y < Bottom;
}

internal sealed record PhysicalMonitorInfo(
    string DeviceName,
    IntRect WorkAreaPx,
    IntRect BoundsPx,
    double Scale,
    bool IsPrimary,
    bool HasMonitorOnLeft,
    bool HasMonitorOnRight);

internal static class WindowBackdropHelper
{
    private const int DWMWA_CLOAK = 13;
    private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
    private const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
    private const int DWMWA_SYSTEMBACKDROP_TYPE = 38;
    private const int DWMWCP_ROUND = 2;
    private const int DWMSBT_TRANSIENTWINDOW = 3;

    private const int SM_XVIRTUALSCREEN = 76;
    private const int SM_YVIRTUALSCREEN = 77;
    private const int SM_CXVIRTUALSCREEN = 78;
    private const int SM_CYVIRTUALSCREEN = 79;

    private const int GWL_EXSTYLE = -20;
    private const long WS_EX_TRANSPARENT = 0x00000020L;
    private const long WS_EX_TOOLWINDOW = 0x00000080L;
    private const long WS_EX_APPWINDOW = 0x00040000L;
    private const long WS_EX_LAYERED = 0x00080000L;

    private const uint SWP_NOSIZE = 0x0001;
    private const uint SWP_NOMOVE = 0x0002;
    private const uint SWP_NOZORDER = 0x0004;
    private const uint SWP_NOACTIVATE = 0x0010;
    private const uint SWP_FRAMECHANGED = 0x0020;

    private const uint MONITOR_DEFAULTTONEAREST = 2;
    private const int MDT_EFFECTIVE_DPI = 0;

    public const int WM_GETMINMAXINFO = 0x0024;
    public const int WM_HOTKEY = 0x0312;
    public const int HOTKEY_ID_TOGGLE = 0xFD01;
    private const uint MOD_ALT = 0x0001;
    private const uint MOD_CONTROL = 0x0002;
    private const uint MOD_NOREPEAT = 0x4000;
    private const uint VK_D = 0x44;

    [ComImport]
    [Guid("56FDF342-FD6D-11d0-958A-006097C9A090")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ITaskbarList
    {
        [PreserveSig] int HrInit();
        [PreserveSig] int AddTab(IntPtr hwnd);
        [PreserveSig] int DeleteTab(IntPtr hwnd);
        [PreserveSig] int ActivateTab(IntPtr hwnd);
        [PreserveSig] int SetActiveAlt(IntPtr hwnd);
    }

    [ComImport]
    [Guid("56FDF344-FD6D-11d0-958A-006097C9A090")]
    private class TaskbarListCom { }

    private static ITaskbarList? _taskbarList;
    private static bool _taskbarListFailed;

    [StructLayout(LayoutKind.Sequential)]
    private struct MARGINS
    {
        public int Left;
        public int Right;
        public int Top;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct AccentPolicy
    {
        public int AccentState;
        public int AccentFlags;
        public int GradientColor;
        public int AnimationId;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WindowCompositionAttributeData
    {
        public int Attribute;
        public IntPtr Data;
        public int SizeOfData;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MINMAXINFO
    {
        public POINT ptReserved;
        public POINT ptMaxSize;
        public POINT ptMaxPosition;
        public POINT ptMinTrackSize;
        public POINT ptMaxTrackSize;
    }

    public static void AllowNarrowMinTrackWidth(IntPtr lParam, int minWidthPx = 2)
    {
        if (lParam == IntPtr.Zero) return;
        try
        {
            var mmi = Marshal.PtrToStructure<MINMAXINFO>(lParam);
            mmi.ptMinTrackSize.X = Math.Max(1, minWidthPx);
            Marshal.StructureToPtr(mmi, lParam, fDeleteOld: false);
        }
        catch { }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MONITORINFOEX
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string szDevice;
    }

    private delegate bool MonitorEnumProc(IntPtr hMonitor, IntPtr hdcMonitor, ref RECT lprcMonitor, IntPtr dwData);

    [DllImport("dwmapi.dll")]
    private static extern int DwmExtendFrameIntoClientArea(IntPtr hWnd, ref MARGINS pMarInset);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int dwAttribute, ref int pvAttribute, int cbAttribute);

    [DllImport("user32.dll")]
    private static extern int SetWindowCompositionAttribute(IntPtr hwnd, ref WindowCompositionAttributeData data);

    [DllImport("user32.dll")]
    private static extern IntPtr GetDC(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern int ReleaseDC(IntPtr hwnd, IntPtr hdc);

    [DllImport("gdi32.dll")]
    private static extern uint GetPixel(IntPtr hdc, int nXPos, int nYPos);

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int nIndex);

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out POINT lpPoint);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

    [DllImport("user32.dll")]
    private static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr lprcClip, MonitorEnumProc lpfnEnum, IntPtr dwData);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool GetMonitorInfoW(IntPtr hMonitor, ref MONITORINFOEX lpmi);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromPoint(POINT pt, uint dwFlags);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint dwFlags);

    [DllImport("shcore.dll")]
    private static extern int GetDpiForMonitor(IntPtr hmonitor, int dpiType, out uint dpiX, out uint dpiY);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hwnd);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern IntPtr GetWindowLongPtr64(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static extern IntPtr SetWindowLongPtr64(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
    private static extern int GetWindowLong32(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongW")]
    private static extern int SetWindowLong32(IntPtr hWnd, int nIndex, int dwNewLong);

    [DllImport("user32.dll")]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll")]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    private static long GetExStyle(IntPtr hwnd) =>
        IntPtr.Size == 8 ? GetWindowLongPtr64(hwnd, GWL_EXSTYLE).ToInt64() : GetWindowLong32(hwnd, GWL_EXSTYLE);

    private static void SetExStyle(IntPtr hwnd, long style)
    {
        if (IntPtr.Size == 8)
            SetWindowLongPtr64(hwnd, GWL_EXSTYLE, new IntPtr(style));
        else
            SetWindowLong32(hwnd, GWL_EXSTYLE, unchecked((int)style));
    }

    // ==================== GLOBAL HOTKEY & WINDOWS STARTUP ====================

    public static bool RegisterGlobalToggleHotkey(Window window)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero) return false;
        try { return RegisterHotKey(hwnd, HOTKEY_ID_TOGGLE, MOD_CONTROL | MOD_ALT | MOD_NOREPEAT, VK_D); }
        catch { return false; }
    }

    public static void UnregisterGlobalToggleHotkey(Window window)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero) return;
        try { UnregisterHotKey(hwnd, HOTKEY_ID_TOGGLE); } catch { }
    }

    public static bool IsRunAtStartupEnabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", writable: false);
            var val = key?.GetValue("WhatHaveIDone") as string;
            return !string.IsNullOrWhiteSpace(val);
        }
        catch { return false; }
    }

    public static void SetRunAtStartup(bool enable)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", writable: true);
            if (key is null) return;
            if (enable)
            {
                var exePath = Environment.ProcessPath;
                if (!string.IsNullOrWhiteSpace(exePath) && File.Exists(exePath))
                    key.SetValue("WhatHaveIDone", $"\"{exePath}\"");
            }
            else
            {
                key.DeleteValue("WhatHaveIDone", throwOnMissingValue: false);
            }
        }
        catch { }
    }

    // ==================== DWM CLOAKING & TASKBAR PRESENCE ====================

    /// <summary>
    /// Completely cloaks the HWND in DWM and makes it click-through when collapsed into the edge,
    /// eliminating any ghost Acrylic blur rectangle from bleeding onto an adjacent monitor!
    /// </summary>
    public static void SetWindowCloakedForCollapse(Window window, bool cloaked)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero) return;

        try
        {
            int cloakVal = cloaked ? 1 : 0;
            DwmSetWindowAttribute(hwnd, DWMWA_CLOAK, ref cloakVal, sizeof(int));

            long ex = GetExStyle(hwnd);
            long updated = cloaked
                ? ex | WS_EX_LAYERED | WS_EX_TRANSPARENT
                : ex & ~WS_EX_TRANSPARENT;
            if (updated != ex)
                SetExStyle(hwnd, updated);
        }
        catch { }
    }

    public static void SetTaskbarPresence(Window window, bool showInBottomTaskbar)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero) return;

        try
        {
            long ex = GetExStyle(hwnd);
            long updated = showInBottomTaskbar
                ? (ex & ~WS_EX_TOOLWINDOW) | WS_EX_APPWINDOW
                : (ex | WS_EX_TOOLWINDOW) & ~WS_EX_APPWINDOW;

            if (updated != ex)
            {
                SetExStyle(hwnd, updated);
                SetWindowPos(hwnd, IntPtr.Zero, 0, 0, 0, 0,
                    SWP_NOMOVE | SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE | SWP_FRAMECHANGED);
            }

            if (!_taskbarListFailed)
            {
                if (_taskbarList is null)
                {
                    _taskbarList = (ITaskbarList)new TaskbarListCom();
                    _taskbarList.HrInit();
                }
                if (showInBottomTaskbar)
                    _taskbarList.AddTab(hwnd);
                else
                    _taskbarList.DeleteTab(hwnd);
            }
        }
        catch
        {
            _taskbarListFailed = true;
        }
    }

    // ==================== PHYSICAL PIXEL MULTI-MONITOR ENGINE ====================

    public static bool TryGetCursorPhysical(out IntPoint pt)
    {
        if (GetCursorPos(out var p))
        {
            pt = new IntPoint(p.X, p.Y);
            return true;
        }
        pt = default;
        return false;
    }

    public static bool TryGetWindowRectPhysical(Window window, out IntRect rect)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd != IntPtr.Zero && GetWindowRect(hwnd, out var r))
        {
            rect = new IntRect(r.Left, r.Top, r.Right, r.Bottom);
            return true;
        }
        rect = default;
        return false;
    }

    public static double GetWindowDpiScale(Window window)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd != IntPtr.Zero)
        {
            try
            {
                uint dpi = GetDpiForWindow(hwnd);
                if (dpi >= 72) return dpi / 96.0;
            }
            catch { }
        }
        var src = PresentationSource.FromVisual(window);
        return src?.CompositionTarget?.TransformToDevice.M11 ?? 1.0;
    }

    public static void MoveWindowPhysical(Window window, int xPx, int yPx)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero) return;
        SetWindowPos(hwnd, IntPtr.Zero, xPx, yPx, 0, 0, SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE);
    }

    public static void SetWindowBoundsPhysical(Window window, int xPx, int yPx, int widthPx, int heightPx)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero) return;
        SetWindowPos(hwnd, IntPtr.Zero, xPx, yPx, Math.Max(4, widthPx), Math.Max(120, heightPx), SWP_NOZORDER | SWP_NOACTIVATE);
    }

    public static IReadOnlyList<PhysicalMonitorInfo> GetAllPhysicalMonitors()
    {
        var rawList = new List<(IntPtr Handle, string Device, IntRect Bounds, IntRect Work, bool Primary, double Scale)>();

        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (IntPtr hMon, IntPtr _, ref RECT _, IntPtr _) =>
        {
            var mi = new MONITORINFOEX { cbSize = Marshal.SizeOf<MONITORINFOEX>() };
            if (!GetMonitorInfoW(hMon, ref mi)) return true;

            double scale = 1.0;
            try
            {
                if (GetDpiForMonitor(hMon, MDT_EFFECTIVE_DPI, out var dpiX, out _) == 0 && dpiX >= 72)
                    scale = dpiX / 96.0;
            }
            catch { }

            var bounds = new IntRect(mi.rcMonitor.Left, mi.rcMonitor.Top, mi.rcMonitor.Right, mi.rcMonitor.Bottom);
            var work = new IntRect(mi.rcWork.Left, mi.rcWork.Top, mi.rcWork.Right, mi.rcWork.Bottom);
            bool primary = (mi.dwFlags & 1) != 0;
            rawList.Add((hMon, mi.szDevice ?? "", bounds, work, primary, scale));
            return true;
        }, IntPtr.Zero);

        if (rawList.Count == 0)
        {
            int w = (int)SystemParameters.PrimaryScreenWidth;
            int h = (int)SystemParameters.PrimaryScreenHeight;
            var fallbackRect = new IntRect(0, 0, Math.Max(800, w), Math.Max(600, h));
            return [new PhysicalMonitorInfo("PRIMARY", fallbackRect, fallbackRect, 1.0, true, false, false)];
        }

        var result = new List<PhysicalMonitorInfo>(rawList.Count);
        foreach (var m in rawList)
        {
            bool hasLeft = rawList.Any(o =>
                o.Handle != m.Handle
                && o.Bounds.Right <= m.Bounds.Left + 16
                && o.Bounds.Bottom > m.Bounds.Top + 32
                && o.Bounds.Top < m.Bounds.Bottom - 32);

            bool hasRight = rawList.Any(o =>
                o.Handle != m.Handle
                && o.Bounds.Left >= m.Bounds.Right - 16
                && o.Bounds.Bottom > m.Bounds.Top + 32
                && o.Bounds.Top < m.Bounds.Bottom - 32);

            result.Add(new PhysicalMonitorInfo(m.Device, m.Work, m.Bounds, m.Scale, m.Primary, hasLeft, hasRight));
        }

        return result;
    }

    public static PhysicalMonitorInfo GetMonitorForCursorPhysical()
    {
        var all = GetAllPhysicalMonitors();
        if (GetCursorPos(out var pt))
        {
            var containing = all.FirstOrDefault(m => m.BoundsPx.Contains(pt.X, pt.Y));
            if (containing is not null) return containing;

            var hMon = MonitorFromPoint(pt, MONITOR_DEFAULTTONEAREST);
            var mi = new MONITORINFOEX { cbSize = Marshal.SizeOf<MONITORINFOEX>() };
            if (hMon != IntPtr.Zero && GetMonitorInfoW(hMon, ref mi))
            {
                var byDev = all.FirstOrDefault(m => string.Equals(m.DeviceName, mi.szDevice, StringComparison.OrdinalIgnoreCase));
                if (byDev is not null) return byDev;
            }
        }
        return all.FirstOrDefault(m => m.IsPrimary) ?? all[0];
    }

    public static PhysicalMonitorInfo GetMonitorForWindowPhysical(Window window, string? preferredDeviceName = null)
    {
        var all = GetAllPhysicalMonitors();
        if (!string.IsNullOrWhiteSpace(preferredDeviceName))
        {
            var matched = all.FirstOrDefault(m => string.Equals(m.DeviceName, preferredDeviceName, StringComparison.OrdinalIgnoreCase));
            if (matched is not null) return matched;
        }

        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd != IntPtr.Zero)
        {
            var hMon = MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST);
            var mi = new MONITORINFOEX { cbSize = Marshal.SizeOf<MONITORINFOEX>() };
            if (hMon != IntPtr.Zero && GetMonitorInfoW(hMon, ref mi))
            {
                var byDev = all.FirstOrDefault(m => string.Equals(m.DeviceName, mi.szDevice, StringComparison.OrdinalIgnoreCase));
                if (byDev is not null) return byDev;
            }
        }

        return all.FirstOrDefault(m => m.IsPrimary) ?? all[0];
    }

    // ==================== ACRYLIC & AMBIENT LUMINANCE ====================

    public static void ApplyAcrylicBackdrop(Window window, bool isDark)
    {
        var helper = new WindowInteropHelper(window);
        var hwnd = helper.Handle;
        if (hwnd == IntPtr.Zero) return;

        var source = HwndSource.FromHwnd(hwnd);
        if (source?.CompositionTarget is not null)
            source.CompositionTarget.BackgroundColor = Colors.Transparent;

        try
        {
            var margins = new MARGINS { Left = -1, Right = -1, Top = -1, Bottom = -1 };
            DwmExtendFrameIntoClientArea(hwnd, ref margins);

            int darkValue = isDark ? 1 : 0;
            DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref darkValue, sizeof(int));

            int corner = DWMWCP_ROUND;
            DwmSetWindowAttribute(hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref corner, sizeof(int));

            int backdrop = DWMSBT_TRANSIENTWINDOW;
            var hr = DwmSetWindowAttribute(hwnd, DWMWA_SYSTEMBACKDROP_TYPE, ref backdrop, sizeof(int));
            if (hr != 0)
            {
                ApplyLegacyAcrylic(hwnd, isDark);
            }
        }
        catch
        {
            ApplyLegacyAcrylic(hwnd, isDark);
        }
    }

    private static void ApplyLegacyAcrylic(IntPtr hwnd, bool isDark)
    {
        try
        {
            var policy = new AccentPolicy
            {
                AccentState = 4,
                AccentFlags = 2,
                GradientColor = isDark ? unchecked((int)0x99141B29) : unchecked((int)0xAAF3F7FC)
            };
            var size = Marshal.SizeOf(policy);
            var ptr = Marshal.AllocHGlobal(size);
            try
            {
                Marshal.StructureToPtr(policy, ptr, false);
                var data = new WindowCompositionAttributeData
                {
                    Attribute = 19,
                    Data = ptr,
                    SizeOfData = size
                };
                SetWindowCompositionAttribute(hwnd, ref data);
            }
            finally
            {
                Marshal.FreeHGlobal(ptr);
            }
        }
        catch { }
    }

    public static double SampleAmbientLuminance(Window window)
    {
        var live = SampleWindowPerimeterLuminance(window);
        if (live >= 0) return live;

        var wallpaper = SampleDesktopWallpaperLuminance();
        if (wallpaper >= 0) return wallpaper;

        return IsSystemDarkMode() ? 0.12 : 0.85;
    }

    private static double SampleWindowPerimeterLuminance(Window window)
    {
        try
        {
            if (!TryGetWindowRectPhysical(window, out var r)) return -1;
            int left = r.Left, top = r.Top, right = r.Right, bottom = r.Bottom;
            if (right <= left || bottom <= top) return -1;

            // Constrain luminance sampling to the owning monitor so adjacent monitor's wallpaper doesn't skew contrast!
            var mon = GetMonitorForWindowPhysical(window);
            var mb = mon.BoundsPx;

            int midX = (left + right) / 2;
            int midY = (top + bottom) / 2;

            var points = new (int X, int Y)[]
            {
                (left - 14, midY),
                (left - 80, midY),
                (left - 18, top + 60),
                (left - 18, bottom - 60),
                (right + 14, midY),
                (right + 80, midY),
                (right + 18, top + 60),
                (midX, top - 14),
                (midX, bottom + 14)
            };

            var hdc = GetDC(IntPtr.Zero);
            if (hdc == IntPtr.Zero) return -1;
            try
            {
                double sum = 0;
                int count = 0;
                foreach (var (x, y) in points)
                {
                    if (!mb.Contains(x, y)) continue;
                    if (x >= left && x <= right && y >= top && y <= bottom) continue;
                    uint pixel = GetPixel(hdc, x, y);
                    if (pixel == 0xFFFFFFFF) continue;
                    byte pr = (byte)(pixel & 0xFF);
                    byte pg = (byte)((pixel >> 8) & 0xFF);
                    byte pb = (byte)((pixel >> 16) & 0xFF);
                    sum += RelativeLuminance(pr, pg, pb);
                    count++;
                }
                return count > 0 ? sum / count : -1;
            }
            finally
            {
                ReleaseDC(IntPtr.Zero, hdc);
            }
        }
        catch
        {
            return -1;
        }
    }

    private static double SampleDesktopWallpaperLuminance()
    {
        try
        {
            using var desktop = Registry.CurrentUser.OpenSubKey(@"Control Panel\Desktop");
            var path = desktop?.GetValue("WallPaper") as string;
            if (!string.IsNullOrWhiteSpace(path) && File.Exists(path))
            {
                using var bmp = new Bitmap(path);
                if (bmp.Width > 0 && bmp.Height > 0)
                {
                    const int cols = 10, rows = 8;
                    double total = 0;
                    int count = 0;
                    for (int y = 0; y < rows; y++)
                    for (int x = 0; x < cols; x++)
                    {
                        int px = Math.Clamp((int)((x + 0.5) * bmp.Width / cols), 0, bmp.Width - 1);
                        int py = Math.Clamp((int)((y + 0.5) * bmp.Height / rows), 0, bmp.Height - 1);
                        var c = bmp.GetPixel(px, py);
                        total += RelativeLuminance(c.R, c.G, c.B);
                        count++;
                    }
                    if (count > 0) return total / count;
                }
            }

            using var colors = Registry.CurrentUser.OpenSubKey(@"Control Panel\Colors");
            var bg = colors?.GetValue("Background") as string;
            if (!string.IsNullOrWhiteSpace(bg))
            {
                var parts = bg.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length >= 3
                    && byte.TryParse(parts[0], out var r)
                    && byte.TryParse(parts[1], out var g)
                    && byte.TryParse(parts[2], out var b))
                {
                    return RelativeLuminance(r, g, b);
                }
            }
        }
        catch { }
        return -1;
    }

    private static bool IsSystemDarkMode()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            if (key?.GetValue("SystemUsesLightTheme") is int sys) return sys == 0;
            if (key?.GetValue("AppsUseLightTheme") is int apps) return apps == 0;
        }
        catch { }
        return true;
    }

    private static double RelativeLuminance(byte r, byte g, byte b)
    {
        static double Lin(byte v)
        {
            double c = v / 255.0;
            return c <= 0.04045 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
        }
        return 0.2126 * Lin(r) + 0.7152 * Lin(g) + 0.0722 * Lin(b);
    }
}
