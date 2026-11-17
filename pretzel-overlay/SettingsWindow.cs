// The settings window: an ordinary window around the settings page (web/settings.html).
using System;
using System.Drawing;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;

namespace Pretzel
{
    class SettingsWindow : Form
    {
        static readonly Color Background = Color.FromArgb(32, 32, 35);
        readonly App app;
        CoreWebView2Controller controller;
        bool ready;

        public SettingsWindow(App app, Icon icon)
        {
            this.app = app;
            Text = "Pretzel's Lyrics Overlay";
            Icon = icon;
            BackColor = Background;
            MaximizeBox = false;
            StartPosition = FormStartPosition.Manual;
            var area = Screen.FromPoint(Cursor.Position).WorkingArea;
            double scale = Native.ScaleAt(new Point(area.Left + 10, area.Top + 10));
            int w = (int)(460 * scale), h = Math.Min((int)(900 * scale), area.Height - (int)(40 * scale));
            Bounds = new Rectangle(area.Left + (area.Width - w) / 2, area.Top + (area.Height - h) / 2, w, h);
            MinimumSize = new Size((int)(420 * scale), (int)(420 * scale));
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            Native.DarkTitleBar(Handle);
        }

        public async void Start(CoreWebView2Environment env, string url, string shim)
        {
            controller = await env.CreateCoreWebView2ControllerAsync(Handle);
            controller.DefaultBackgroundColor = Background;
            controller.Bounds = ClientRectangle;
            var web = controller.CoreWebView2;
            App.LockDown(web);
            await web.AddScriptToExecuteOnDocumentCreatedAsync(shim);
            web.WebMessageReceived += (s, e) =>
            {
                string reply = app.FromSettingsPage(e.WebMessageAsJson);
                if (reply != null) web.PostWebMessageAsJson(reply);
            };
            web.NavigationCompleted += (s, e) => ready = true;
            web.Navigate(url);
        }

        public void Push(string dataJson)
        {
            if (!ready || controller == null) return;
            try { controller.CoreWebView2.PostWebMessageAsJson("{\"channel\":\"settings:update\",\"value\":" + dataJson + "}"); } catch (Exception) { }
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            if (controller != null) controller.Bounds = ClientRectangle;
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            controller?.Close();
            controller = null;
            base.OnFormClosed(e);
        }
    }
}
