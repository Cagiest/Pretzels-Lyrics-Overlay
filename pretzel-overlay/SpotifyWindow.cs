// Signed in to Spotify (optional), inside the app: Spotify's own website in a window of the app's, which stays
// hidden once you've signed in. The website's sign-in is what asks Spotify which track your account is playing
// (on any device: the desktop app, the web player, your phone), so Spicy Lyrics can be asked for exactly that
// track. Windows only gets the song's name from Spotify, and finding the track from a name fails for songs the
// lookup services don't know yet (new releases). No developer app needed.
// The website's access token is read off its own requests to Spotify and kept in memory only; the sign-in itself
// is the website's cookies, in the app's WebView2 folder. Not an official API: it may need fixing when Spotify
// changes its website.
using System;
using System.Drawing;
using System.Net.Http;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;

namespace Pretzel
{
    class SpotifyWindow : Form
    {
        static readonly HttpClient http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
        const string Home = "https://open.spotify.com/";
        const string Login = "https://accounts.spotify.com/login?continue=https%3A%2F%2Fopen.spotify.com%2F";
        readonly Action changed;
        CoreWebView2Controller controller;
        string token = "";
        bool signingIn, closing;

        public bool SignedIn { get; private set; }
        public string Status { get; private set; } = "";
        public event Action SignedInChanged;

        public SpotifyWindow(Icon icon, Action changed)
        {
            this.changed = changed;
            Text = "Sign in to Spotify";
            Icon = icon;
            BackColor = Color.FromArgb(18, 18, 18);
            StartPosition = FormStartPosition.Manual;
            ShowInTaskbar = true;
            var area = Screen.FromPoint(Cursor.Position).WorkingArea;
            double scale = Native.ScaleAt(new Point(area.Left + 10, area.Top + 10));
            int w = (int)(480 * scale), h = Math.Min((int)(760 * scale), area.Height - (int)(40 * scale));
            Bounds = new Rectangle(area.Left + (area.Width - w) / 2, area.Top + (area.Height - h) / 2, w, h);
            var _ = Handle; // the window exists (hidden) so the website can run in it
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            Native.DarkTitleBar(Handle);
        }

        // closing it while signing in only hides it
        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (!closing && e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; Hide(); signingIn = false; Note(SignedIn ? "Signed in." : "Not signed in."); }
            base.OnFormClosing(e);
        }

        public void Shutdown() { closing = true; controller?.Close(); controller = null; Close(); }

        public async Task Start(CoreWebView2Environment env)
        {
            controller = await env.CreateCoreWebView2ControllerAsync(Handle);
            controller.DefaultBackgroundColor = BackColor;
            controller.Bounds = ClientRectangle;
            var web = controller.CoreWebView2;
            web.Settings.AreDefaultContextMenusEnabled = false;
            web.Settings.IsStatusBarEnabled = false;
            // the website's own requests carry its access token
            web.AddWebResourceRequestedFilter("https://api-partner.spotify.com/*", CoreWebView2WebResourceContext.All);
            web.AddWebResourceRequestedFilter("https://api.spotify.com/*", CoreWebView2WebResourceContext.All);
            web.AddWebResourceRequestedFilter("https://*.spclient.spotify.com/*", CoreWebView2WebResourceContext.All);
            web.WebResourceRequested += (s, e) =>
            {
                try
                {
                    string auth = e.Request.Headers.Contains("Authorization") ? e.Request.Headers.GetHeader("Authorization") : "";
                    if (auth.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) && auth.Length > 40 && auth != token)
                    {
                        token = auth;
                    }
                }
                catch (Exception) { }
            };
            // links to other sites open in the browser, not here
            web.NewWindowRequested += (s, e) => { e.Handled = true; try { System.Diagnostics.Process.Start(e.Uri); } catch (Exception) { } };
            web.NavigationCompleted += (s, e) =>
            {
                App.Log("spotify: loaded " + web.Source + (e.IsSuccess ? "" : " (failed: " + e.WebErrorStatus + ")"));
                if (signingIn && !e.IsSuccess) Note("Spotify's sign-in page didn't load (" + e.WebErrorStatus + ").");
                // back on the web player after signing in: out of the way again
                if (signingIn && web.Source.StartsWith(Home)) { signingIn = false; Hide(); Note("Checking…"); }
                if (web.Source.StartsWith(Home)) { var t = new Timer { Interval = 4000 }; t.Tick += async (a, b) => { t.Dispose(); await Check(); }; t.Start(); }
            };
            web.Navigate(Home);
        }

        public void SignIn()
        {
            if (controller == null) return;
            signingIn = true;
            Note("Sign in, in the window that opened…");
            if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
            Show();
            Activate();
            Reveal();
            controller.CoreWebView2.Navigate(Login);
        }

        public async void SignOut()
        {
            if (controller == null) return;
            token = "";
            SetSignedIn(false);
            Note("");
            try
            {
                var cookies = controller.CoreWebView2.CookieManager;
                foreach (var domain in new[] { ".spotify.com", "open.spotify.com", "accounts.spotify.com", "spotify.com" })
                    foreach (var c in await cookies.GetCookiesAsync("https://" + domain.TrimStart('.') + "/")) cookies.DeleteCookie(c);
            }
            catch (Exception) { }
            controller.CoreWebView2.Navigate(Home);
        }

        // Signed in or not, from the page itself (its token also exists when signed out, and Spotify often answers
        // the website's token with "too many requests" when it's used on the public API)
        const string Probe = @"(() => {
            const out = { ready: !!document.querySelector('[data-testid=""root""]'), loggedOut: !!document.querySelector('[data-testid=""login-button""]'), id: '', title: '' };
            const w = document.querySelector('[data-testid=""now-playing-widget""]');
            if (w) for (const a of w.querySelectorAll('a[href]')) {
                const h = decodeURIComponent(a.getAttribute('href') || '');
                const m = h.match(/spotify:track:([A-Za-z0-9]{22})/) || h.match(/\/track\/([A-Za-z0-9]{22})/);
                if (m) { out.id = m[1]; out.title = (w.querySelector('[data-testid=""context-item-info-title""]') || a).textContent.trim(); break; }
            }
            return out;
        })()";

        async Task<System.Collections.Generic.Dictionary<string, object>> Page()
        {
            if (controller == null) return null;
            try { return Json.ReadObject(await controller.CoreWebView2.ExecuteScriptAsync(Probe)); } catch (Exception) { return null; }
        }

        async Task Check()
        {
            var page = await Page();
            if (page == null || !page.Flag("ready")) return;
            App.Log("spotify: page " + (page.Flag("loggedOut") ? "signed out" : "signed in") + (page.Str("id").Length > 0 ? ", playing " + page.Str("id") : ""));
            if (page.Flag("loggedOut")) { SetSignedIn(false); if (!signingIn) Note("Not signed in."); }
            else { SetSignedIn(true); if (!signingIn) Note("Signed in."); }
        }

        bool known; // checked at least once
        void SetSignedIn(bool value)
        {
            if (SignedIn == value && known) return;
            known = true;
            SignedIn = value;
            SignedInChanged?.Invoke();
        }

        void Note(string text) { Status = text; changed(); }

        async Task<(int status, System.Collections.Generic.Dictionary<string, object> json)> Get(string url)
        {
            string auth = token;
            if (auth.Length == 0) return (0, null);
            try
            {
                var req = new HttpRequestMessage(HttpMethod.Get, url);
                req.Headers.TryAddWithoutValidation("Authorization", auth);
                var res = await http.SendAsync(req);
                int code = (int)res.StatusCode;
                if (code != 200) return (code, null);
                return (200, Json.ReadObject(await res.Content.ReadAsStringAsync()));
            }
            catch (Exception) { return (0, null); }
        }

        DateTime apiRestUntil = DateTime.MinValue;

        // what your account is playing: (track id, name), or null. Spotify's API (only when a song starts: a few
        // requests every few minutes); otherwise, or when it's busy, the player bar of the page, which shows what
        // plays on your other devices too and costs no requests.
        public async Task<(string id, string name)?> NowPlaying(bool askApi)
        {
            await Check();
            if (!SignedIn) return null;
            if (askApi && DateTime.UtcNow >= apiRestUntil)
            {
                var now = await Get("https://api.spotify.com/v1/me/player/currently-playing");
                App.Log("spotify: currently-playing " + now.status);
                if (now.status == 200 && now.json != null && now.json.TryGetValue("item", out var it) && it is System.Collections.Generic.Dictionary<string, object> item)
                    return (item.Str("id"), item.Str("name"));
                if (now.status == 204) return null; // nothing playing
                if (now.status == 401) token = ""; // an old token: the page gets a new one when it next talks to Spotify
                if (now.status == 429 || now.status == 403) apiRestUntil = DateTime.UtcNow.AddMinutes(2);
            }
            var page = await Page();
            if (page != null && page.Str("id").Length == 22) return (page.Str("id"), page.Str("title"));
            return null;
        }

        // Spotify's own search, for songs playing elsewhere (YouTube, other players): the track ids that fit the
        // name and length, best first. One request per new song. Null when not signed in or Spotify says no
        // (the other lookups take over).
        public async Task<System.Collections.Generic.List<string>> Search(string title, string artist, double dur)
        {
            if (!SignedIn || DateTime.UtcNow < apiRestUntil || title.Length == 0) return null;
            string q = "track:" + title + (artist.Length > 0 ? " artist:" + artist : "");
            var found = await Get("https://api.spotify.com/v1/search?type=track&limit=10&q=" + Uri.EscapeDataString(q));
            App.Log("spotify: search " + found.status);
            if (found.status == 429 || found.status == 403) { apiRestUntil = DateTime.UtcNow.AddMinutes(2); return null; }
            if (found.status == 401) { token = ""; return null; }
            if (found.status != 200 || found.json == null) return null;
            var tracks = (found.json.TryGetValue("tracks", out var t) ? t as System.Collections.Generic.Dictionary<string, object> : null);
            var items = (tracks != null && tracks.TryGetValue("items", out var i) ? i as object[] : null) ?? new object[0];
            string want = Lyrics.Plain(title);
            var ids = new System.Collections.Generic.List<(string id, int score)>();
            foreach (var o in items)
            {
                if (!(o is System.Collections.Generic.Dictionary<string, object> item) || item.Str("id").Length != 22) continue;
                string got = Lyrics.Plain(item.Str("name"));
                bool named = got == want || (want.Length > 3 && (got.Contains(want) || want.Contains(got)));
                double diff = dur > 0 ? Math.Abs(item.Num("duration_ms") / 1000 - dur) : 0;
                if (!named || diff > 4) continue; // another song, or another recording (lyrics times would be off)
                ids.Add((item.Str("id"), (got == want ? 10 : 0) - (int)diff));
            }
            ids.Sort((a, b) => b.score.CompareTo(a.score));
            return ids.ConvertAll(x => x.id);
        }

        // the page was made while the window was hidden: it only draws once told the window is on screen
        void Reveal()
        {
            if (controller == null) return;
            controller.Bounds = ClientRectangle;
            controller.IsVisible = Visible;
            try { controller.NotifyParentWindowPositionChanged(); } catch (Exception) { }
        }

        protected override void OnVisibleChanged(EventArgs e)
        {
            base.OnVisibleChanged(e);
            Reveal();
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            if (controller != null) controller.Bounds = ClientRectangle;
        }
    }
}
