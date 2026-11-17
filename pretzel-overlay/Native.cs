// Windows calls the app needs that .NET doesn't wrap: DirectComposition (the see-through overlay windows),
// window styles, DPI, hotkeys and the dark title bar.
using System;
using System.Drawing;
using System.Runtime.InteropServices;

namespace Pretzel
{
    static class Native
    {
        public const int GWL_EXSTYLE = -20;
        public const int WS_EX_TRANSPARENT = 0x20, WS_EX_TOOLWINDOW = 0x80, WS_EX_TOPMOST = 0x8, WS_EX_NOACTIVATE = 0x08000000;
        public const int WS_EX_LAYERED = 0x80000, WS_EX_NOREDIRECTIONBITMAP = 0x00200000;
        public const int WM_NCHITTEST = 0x84, WM_DPICHANGED = 0x02E0, WM_EXITSIZEMOVE = 0x0232, WM_HOTKEY = 0x0312;
        public const int WM_GETMINMAXINFO = 0x24, WM_MOUSEACTIVATE = 0x21, WM_SIZE = 0x05;
        public const int HTCAPTION = 2, HTBOTTOMRIGHT = 17, MA_NOACTIVATE = 3;

        [DllImport("dcomp.dll")] public static extern int DCompositionCreateDevice2(IntPtr renderingDevice, ref Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object device);
        [DllImport("user32.dll")] public static extern int GetWindowLong(IntPtr h, int index);
        [DllImport("user32.dll")] public static extern int SetWindowLong(IntPtr h, int index, int value);
        [DllImport("user32.dll")] public static extern bool SetLayeredWindowAttributes(IntPtr h, uint key, byte alpha, uint flags);
        [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
        [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h, int cmd);
        [DllImport("user32.dll")] public static extern uint GetDpiForWindow(IntPtr h);
        [DllImport("user32.dll")] public static extern IntPtr MonitorFromPoint(Point p, uint flags);
        [DllImport("shcore.dll")] public static extern int GetDpiForMonitor(IntPtr monitor, int type, out uint x, out uint y);
        [DllImport("user32.dll")] public static extern bool RegisterHotKey(IntPtr h, int id, uint mods, uint key);
        [DllImport("user32.dll")] public static extern bool UnregisterHotKey(IntPtr h, int id);
        [DllImport("dwmapi.dll")] public static extern int DwmSetWindowAttribute(IntPtr h, int attr, ref int value, int size);

        public static readonly IntPtr HWND_TOPMOST = new IntPtr(-1);
        public const uint SWP_NOSIZE = 1, SWP_NOMOVE = 2, SWP_NOACTIVATE = 0x10, SWP_FRAMECHANGED = 0x20;
        public const int SW_HIDE = 0, SW_SHOWNOACTIVATE = 4;

        // DPI scale (1 = 96 dpi) of the screen a point is on
        public static double ScaleAt(Point p)
        {
            try
            {
                var monitor = MonitorFromPoint(p, 2 /* nearest */);
                if (GetDpiForMonitor(monitor, 0, out uint x, out uint _) == 0 && x > 0) return x / 96.0;
            }
            catch (Exception) { }
            return 1;
        }

        public static void DarkTitleBar(IntPtr h)
        {
            int on = 1;
            try { DwmSetWindowAttribute(h, 20 /* DWMWA_USE_IMMERSIVE_DARK_MODE */, ref on, 4); } catch (Exception) { }
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    struct MINMAXINFO { public Point Reserved, MaxSize, MaxPosition, MinTrackSize, MaxTrackSize; }

    // DirectComposition, just the parts used: a device, a target for a window, and a visual for WebView2 to draw into.
    // The interface lists every method up to the ones called, in Windows' order, so the right ones are called.
    [ComImport, Guid("5F4633FE-1E08-4CB8-8C75-CE24333F5602"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IDCompositionDesktopDevice
    {
        void Commit();
        void WaitForCommitCompletion();
        void GetFrameStatistics();
        [return: MarshalAs(UnmanagedType.IUnknown)] object CreateVisual();
        void CreateSurfaceFactory(); void CreateSurface(); void CreateVirtualSurface(); void CreateTranslateTransform();
        void CreateScaleTransform(); void CreateRotateTransform(); void CreateSkewTransform(); void CreateMatrixTransform();
        void CreateTransformGroup(); void CreateTranslateTransform3D(); void CreateScaleTransform3D(); void CreateRotateTransform3D();
        void CreateMatrixTransform3D(); void CreateTransform3DGroup(); void CreateEffectGroup(); void CreateRectangleClip(); void CreateAnimation();
        IDCompositionTarget CreateTargetForHwnd(IntPtr hwnd, [MarshalAs(UnmanagedType.Bool)] bool topmost);
    }

    [ComImport, Guid("EACDD04C-117E-4E17-88F4-D1B12B0E3D89"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IDCompositionTarget { void SetRoot([MarshalAs(UnmanagedType.IUnknown)] object visual); }
}
