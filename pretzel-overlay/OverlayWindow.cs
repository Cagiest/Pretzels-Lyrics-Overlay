// One overlay: a borderless, always-on-top window that is see-through except for what the page draws.
// WebView2 draws into a DirectComposition visual on a window with no surface of its own (WS_EX_NOREDIRECTIONBITMAP),
// so the page's transparency, glow and aura blend straight onto whatever is behind it.
// Unlocked: drag anywhere to move, the bottom-right corner to resize (Windows does both).
// Locked: clicks go through to the window underneath (layered + transparent).
using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;

namespace Pretzel
{
    class OverlayWindow : Form
    {
        public readonly string Part; // "lyrics" or "info"
        readonly App app;
        IDCompositionDesktopDevice device;
        IDCompositionTarget target;
        object visual;
        CoreWebView2CompositionController composition;
        CoreWebView2Controller controller;
        public bool Ready { get; private set; }
        bool locked;
        bool hiddenNow = true;
        bool hovered;

        public OverlayWindow(App app, string part, Rectangle bounds)
        {
            this.app = app;
            Part = part;
            Text = part == "info" ? "Pretzel's Lyrics Overlay: now playing" : "Pretzel's Lyrics Overlay";
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            Bounds = bounds;
            TopMost = true;
        }

        protected override CreateParams CreateParams
        {
            get
            {
                var p = base.CreateParams;
                p.ExStyle |= Native.WS_EX_NOREDIRECTIONBITMAP | Native.WS_EX_TOOLWINDOW | Native.WS_EX_TOPMOST | Native.WS_EX_NOACTIVATE;
                return p;
            }
        }

        protected override bool ShowWithoutActivation => true;

        double DpiScale => Math.Max(1, Native.GetDpiForWindow(Handle)) / 96.0;

        public async void Start(CoreWebView2Environment env, string url, string shim)
        {
            var handle = Handle; // creates the window
            var iid = new Guid("5F4633FE-1E08-4CB8-8C75-CE24333F5602");
            Marshal.ThrowExceptionForHR(Native.DCompositionCreateDevice2(IntPtr.Zero, ref iid, out object dev));
            device = (IDCompositionDesktopDevice)dev;
            target = device.CreateTargetForHwnd(handle, true);
            visual = device.CreateVisual();
            target.SetRoot(visual);

            composition = await env.CreateCoreWebView2CompositionControllerAsync(handle);
            composition.RootVisualTarget = visual;
            controller = (CoreWebView2Controller)composition;
            controller.DefaultBackgroundColor = Color.Transparent;
            controller.ShouldDetectMonitorScaleChanges = false;
            controller.RasterizationScale = DpiScale;
            controller.Bounds = new Rectangle(0, 0, ClientSize.Width, ClientSize.Height);
            controller.IsVisible = true;
            device.Commit();

            var web = controller.CoreWebView2;
            App.LockDown(web);
            await web.AddScriptToExecuteOnDocumentCreatedAsync(shim);
            web.NavigationCompleted += (s, e) => { Ready = true; app.PageLoaded(this); };
            web.WebMessageReceived += (s, e) => app.FromOverlayPage(e.WebMessageAsJson);
            web.Navigate(url);
        }

        // channel and value as the page's overlay.on(channel, fn) gets them; value is JSON text
        public void Post(string channel, string valueJson)
        {
            if (!Ready || controller == null) return;
            try { controller.CoreWebView2.PostWebMessageAsJson("{\"channel\":" + Json.Write(channel) + ",\"value\":" + valueJson + "}"); }
            catch (Exception) { }
        }

        public void SetLocked(bool on)
        {
            if (on == locked && IsHandleCreated) return;
            locked = on;
            int ex = Native.GetWindowLong(Handle, Native.GWL_EXSTYLE);
            ex = on ? ex | Native.WS_EX_LAYERED | Native.WS_EX_TRANSPARENT : ex & ~(Native.WS_EX_LAYERED | Native.WS_EX_TRANSPARENT);
            Native.SetWindowLong(Handle, Native.GWL_EXSTYLE, ex);
            if (on) Native.SetLayeredWindowAttributes(Handle, 0, 255, 2);
            Native.SetWindowPos(Handle, Native.HWND_TOPMOST, 0, 0, 0, 0, Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE | Native.SWP_FRAMECHANGED);
        }

        public void SetHidden(bool hide)
        {
            if (hide == hiddenNow) return;
            hiddenNow = hide;
            Native.ShowWindow(Handle, hide ? Native.SW_HIDE : Native.SW_SHOWNOACTIVATE);
            if (!hide) KeepOnTop();
        }

        public bool IsShown => !hiddenNow;

        public void KeepOnTop() => Native.SetWindowPos(Handle, Native.HWND_TOPMOST, 0, 0, 0, 0, Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);

        // fades while the mouse is over it (locked windows get no mouse messages, so App polls the cursor)
        public void SetHovered(bool over)
        {
            if (over == hovered) return;
            hovered = over;
            Post("hover", over ? "true" : "false");
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            if (controller != null) controller.Bounds = new Rectangle(0, 0, ClientSize.Width, ClientSize.Height);
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (!app.Quitting) { e.Cancel = true; app.HidePart(Part); return; }
            base.OnFormClosing(e);
        }

        protected override void WndProc(ref Message m)
        {
            switch (m.Msg)
            {
                case Native.WM_NCHITTEST:
                    {
                        long lp = m.LParam.ToInt64();
                        var p = PointToClient(new Point((short)(lp & 0xFFFF), (short)((lp >> 16) & 0xFFFF)));
                        int grip = (int)(20 * DpiScale);
                        m.Result = (IntPtr)(p.X >= ClientSize.Width - grip && p.Y >= ClientSize.Height - grip ? Native.HTBOTTOMRIGHT : Native.HTCAPTION);
                        return;
                    }
                case Native.WM_MOUSEACTIVATE:
                    m.Result = (IntPtr)Native.MA_NOACTIVATE;
                    return;
                case Native.WM_GETMINMAXINFO:
                    {
                        base.WndProc(ref m);
                        var info = Marshal.PtrToStructure<MINMAXINFO>(m.LParam);
                        double s = IsHandleCreated ? DpiScale : 1;
                        info.MinTrackSize = Part == "info" ? new Point((int)(120 * s), (int)(40 * s)) : new Point((int)(220 * s), (int)(70 * s));
                        Marshal.StructureToPtr(info, m.LParam, false);
                        return;
                    }
                case Native.WM_EXITSIZEMOVE:
                    base.WndProc(ref m);
                    app.BoundsChanged(this);
                    return;
                case Native.WM_DPICHANGED:
                    {
                        var r = Marshal.PtrToStructure<RECT>(m.LParam);
                        Native.SetWindowPos(Handle, IntPtr.Zero, r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top, Native.SWP_NOACTIVATE);
                        if (controller != null) controller.RasterizationScale = ((int)m.WParam.ToInt64() & 0xFFFF) / 96.0;
                        m.Result = IntPtr.Zero;
                        return;
                    }
            }
            base.WndProc(ref m);
        }

        [StructLayout(LayoutKind.Sequential)]
        struct RECT { public int Left, Top, Right, Bottom; }
    }
}
