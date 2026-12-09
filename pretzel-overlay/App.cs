// The app: two overlays (lyrics with the aura, and now playing), the settings window, the tray icon, the
// shortcuts, starting with Windows, and where songs come from:
//   - any player: Windows' media controls (Media.cs), lyrics from LRCLIB (Lyrics.cs), colours from the cover;
//   - SoundCloud with the LiquidCloud userscript: it posts its own lyrics and position to 127.0.0.1:8766/state
//     (Server.cs). While it's sending and either it is playing or nothing else is, it wins.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Win32;

namespace Pretzel
{
    class App : ApplicationContext
    {
        public const string Name = "Pretzel's Lyrics Overlay";
        public static string Version => typeof(App).Assembly.GetName().Version.ToString(3);
        const string UserscriptPage = "https://github.com/Cagiest/LiquidCloud";
        const string Host = "https://app.pretzel/";

        readonly bool test;
        readonly string webFolder;
        readonly Settings settings;
        readonly Icon icon;
        readonly Dictionary<string, OverlayWindow> windows = new Dictionary<string, OverlayWindow>();
        SettingsWindow settingsWindow;
        CoreWebView2Environment env;
        readonly NotifyIcon tray;
        readonly HotkeyWindow hotkeys;
        readonly Media media = new Media();
        readonly Spicy spicy;
        string spicyStatus = "";
        int spicyRequests;
        readonly Dictionary<int, TaskCompletionSource<(int status, object lyrics)>> spicyWaiting = new Dictionary<int, TaskCompletionSource<(int, object)>>();
        public bool Quitting { get; private set; }

        SpotifyWindow account;   // signed in to Spotify (made when needed)
        readonly string dataFolder;   // %APPDATA%\Pretzel's Lyrics Overlay: settings.json (settings and positions), spotify-ids.json

        public App(bool test, string webFolder, string dataFolder, string cacheFolder)
        {
            this.test = test;
            this.webFolder = webFolder;
            this.dataFolder = dataFolder;
            settings = new Settings(Path.Combine(dataFolder, "settings.json"));
            // saved straight away when Windows shuts down or signs out (normally saved 0.3 s after a change)
            Microsoft.Win32.SystemEvents.SessionEnding += (s, e) => settings.Flush();
            Application.ApplicationExit += (s, e) => settings.Flush();
            spicy = new Spicy(dataFolder);
            using (var s = typeof(App).Assembly.GetManifestResourceStream("icon.ico")) icon = new Icon(s);

            tray = new NotifyIcon { Icon = new Icon(icon, SystemInformation.SmallIconSize), Text = Name, Visible = true };
            tray.MouseClick += (s, e) => { if (e.Button == MouseButtons.Left) OpenSettings(); };
            BuildMenu();

            hotkeys = new HotkeyWindow();
            hotkeys.Pressed += id => { if (id == 1) ToggleLock(); else if (id == 2) ToggleHidden(); };
            hotkeys.Register(1, 'L');
            hotkeys.Register(2, 'H');

            ApplyLogin();
            int port = !test ? 8766 : Program.TestSlot == 2 ? 8768 : 8767;
            var server = new Server(port, FromUserscript, FromSpotifyPage);
            server.Start();

            var timer = new Timer { Interval = 100 };
            int ticks = 0;
            timer.Tick += (s, e) => { Hover(); ++ticks; if (ticks % 20 == 0) Every2s(); if (ticks % 50 == 0) { var _ = PollSpotify(); } };
            timer.Start();

            Start(cacheFolder);
        }

        async void Start(string cacheFolder)
        {
            try
            {
                env = await CoreWebView2Environment.CreateAsync(null, cacheFolder, new CoreWebView2EnvironmentOptions("--disable-features=msSmartScreenProtection --disable-background-timer-throttling --disable-renderer-backgrounding --disable-backgrounding-occluded-windows"));
            }
            catch (Exception)
            {
                if (MessageBox.Show("Pretzel's Lyrics Overlay needs Microsoft's WebView2 Runtime, which comes with Windows 11. Open the download page?",
                        Name, MessageBoxButtons.YesNo, MessageBoxIcon.Warning) == DialogResult.Yes)
                    Process.Start("https://developer.microsoft.com/microsoft-edge/webview2/");
                Quit();
                return;
            }
            foreach (var part in new[] { "lyrics", "info" })
            {
                var w = new OverlayWindow(this, part, ToScreen(StartBounds(part)));
                windows[part] = w;
                w.Start(env, Host + "overlay.html?part=" + part, OverlayShim);
            }
            if (settings.Bool("spotifySignedIn")) { var _ = StartSpotify(); }
            if (test && Environment.GetEnvironmentVariable("PRETZEL_SPOTIFY_SIGNIN") == "1") SpotifySignIn(); // testing the sign-in window
            ApplyHidden();
            media.State += FromSystem;
            media.Cover += FromSystemCover;
            media.Start();
            if (settings.IsFirstRun) { settings.Flush(); OpenSettings(); } // the first time, show where everything is
        }

        // every page: only this app's pages, nothing opens elsewhere, no browser extras
        public static void LockDown(CoreWebView2 web)
        {
            web.SetVirtualHostNameToFolderMapping("app.pretzel", Program.WebFolder, CoreWebView2HostResourceAccessKind.Allow);
            var s = web.Settings;
            s.AreDefaultContextMenusEnabled = false;
            s.AreDevToolsEnabled = Program.Test;
            s.IsStatusBarEnabled = false;
            s.IsZoomControlEnabled = false;
            s.AreBrowserAcceleratorKeysEnabled = false;
            s.IsPasswordAutosaveEnabled = false;
            s.IsGeneralAutofillEnabled = false;
            web.NavigationStarting += (o, e) => { if (!e.Uri.StartsWith(Host)) e.Cancel = true; };
            // only the lyrics credit's links (Spicy Lyrics profiles) leave the app, in the default browser
            web.NewWindowRequested += (o, e) =>
            {
                e.Handled = true;
                if (e.Uri.StartsWith("https://spicylyrics.org/")) { try { Process.Start(e.Uri); } catch (Exception) { } }
            };
        }

        // the overlay pages' window.overlay (they were written for Electron's preload)
        const string OverlayShim = @"(() => {
  const handlers = {};
  window.chrome.webview.addEventListener('message', (e) => { const m = e.data || {}; (handlers[m.channel] || []).forEach(fn => fn(m.value)); });
  window.overlay = {
    on: (channel, fn) => { if (['settings', 'state', 'hover', 'audio'].includes(channel)) (handlers[channel] = handlers[channel] || []).push(fn); },
    resizeStart() {}, resizeEnd() {}
  };
})();";

        // the settings page's window.lyricsOverlay
        const string SettingsShim = @"(() => {
  let next = 0; const waiting = {}; const listeners = [];
  window.chrome.webview.addEventListener('message', (e) => {
    const m = e.data || {};
    if (m.channel === 'reply' && waiting[m.id]) { waiting[m.id](m.value); delete waiting[m.id]; }
    else if (m.channel === 'settings:update') listeners.forEach(fn => fn(m.value));
  });
  window.lyricsOverlay = {
    get: () => new Promise((resolve) => { const id = ++next; waiting[id] = resolve; window.chrome.webview.postMessage({ type: 'get', id }); }),
    set: (patch) => window.chrome.webview.postMessage({ type: 'set', patch }),
    action: (name, value) => window.chrome.webview.postMessage({ type: 'action', name, value }),
    onUpdate: (fn) => listeners.push(fn)
  };
})();";

        /* ---------- Positions (saved in 96-dpi pixels, like the previous version) ---------- */

        static double PrimaryScale => Native.ScaleAt(new Point(Screen.PrimaryScreen.Bounds.Left + 1, Screen.PrimaryScreen.Bounds.Top + 1));

        static Rectangle ToScreen(RectangleF r)
        {
            double s = PrimaryScale;
            return new Rectangle((int)Math.Round(r.X * s), (int)Math.Round(r.Y * s), (int)Math.Round(r.Width * s), (int)Math.Round(r.Height * s));
        }

        static Dictionary<string, object> FromScreen(Rectangle r)
        {
            double s = PrimaryScale;
            return new Dictionary<string, object> { ["x"] = Math.Round(r.X / s), ["y"] = Math.Round(r.Y / s), ["width"] = Math.Round(r.Width / s), ["height"] = Math.Round(r.Height / s) };
        }

        double FittedHeight()
        {
            double lines = settings.Number("lines");
            if (lines == 0) lines = 3;
            return Math.Round(settings.Number("fontSize") * (1.2 * lines + 0.35 * (lines - 1) + 0.9) + 40);
        }

        // lyrics: bottom centre of the main screen; now playing: just above the lyrics, at their left edge
        RectangleF DefaultBounds(string part)
        {
            double s = PrimaryScale;
            var a = Screen.PrimaryScreen.WorkingArea;
            var area = new RectangleF((float)(a.X / s), (float)(a.Y / s), (float)(a.Width / s), (float)(a.Height / s));
            float width = Math.Min(900, area.Width - 80);
            float height = (float)FittedHeight();
            var lyrics = new RectangleF((float)Math.Round(area.X + (area.Width - width) / 2), (float)Math.Round(area.Y + area.Height - height - 90), width, height);
            if (part == "lyrics") return lyrics;
            float infoHeight = (float)settings.Number("coverSize") + 28;
            return new RectangleF(lyrics.X, lyrics.Y - infoHeight - 12, Math.Max(260, (float)settings.Number("coverSize") + 300), infoHeight);
        }

        // the saved spot, unless it's no longer on any screen (a monitor was unplugged)
        RectangleF StartBounds(string part)
        {
            var b = settings.Values[part == "info" ? "infoBounds" : "bounds"] as Dictionary<string, object>;
            if (b == null || b.Num("width") < 50 || b.Num("height") < 30) return DefaultBounds(part);
            var r = new RectangleF((float)b.Num("x"), (float)b.Num("y"), (float)b.Num("width"), (float)b.Num("height"));
            var onScreen = ToScreen(r);
            bool visible = Screen.AllScreens.Any(sc => onScreen.X + 60 < sc.WorkingArea.Right && onScreen.Right - 60 > sc.WorkingArea.Left
                                                       && onScreen.Y + 30 < sc.WorkingArea.Bottom && onScreen.Bottom - 30 > sc.WorkingArea.Top);
            return visible ? r : DefaultBounds(part);
        }

        public void BoundsChanged(OverlayWindow w) => settings.SetRaw(w.Part == "info" ? "infoBounds" : "bounds", FromScreen(w.Bounds));

        void FitHeight()
        {
            if (settings.Number("lines") == 0 || !windows.TryGetValue("lyrics", out var w)) return; // filling the window: its height is yours
            var b = w.Bounds;
            w.Bounds = new Rectangle(b.X, b.Y, b.Width, (int)Math.Round(FittedHeight() * PrimaryScale));
            BoundsChanged(w);
        }

        void ResetPositions()
        {
            foreach (var w in windows.Values) { w.Bounds = ToScreen(DefaultBounds(w.Part)); BoundsChanged(w); }
        }

        /* ---------- Showing, hiding, locking ---------- */

        bool IsHidden(string part) => settings.Bool(part == "info" ? "infoHidden" : "hidden")
            || (part == "info" && !settings.Bool("showCover") && !settings.Bool("showTitle") && !settings.Bool("showArtist"));

        void ApplyHidden()
        {
            foreach (var w in windows.Values) if (w.Ready || w.IsShown) w.SetHidden(IsHidden(w.Part));
            ApplyLock();
        }

        void ApplyLock()
        {
            foreach (var w in windows.Values) w.SetLocked(settings.Bool("locked"));
        }

        void ToggleLock() { settings.TrySet("locked", !settings.Bool("locked")); ApplyLock(); SettingsChanged(); }

        // both together: shown if either is hidden, otherwise hidden
        void ToggleHidden()
        {
            bool hide = !(settings.Bool("hidden") || settings.Bool("infoHidden"));
            settings.TrySet("hidden", hide);
            settings.TrySet("infoHidden", hide);
            ApplyHidden();
            SettingsChanged();
        }

        public void HidePart(string part)
        {
            settings.TrySet(part == "info" ? "infoHidden" : "hidden", true);
            ApplyHidden();
            SettingsChanged();
        }

        // starting it again brings both back if they were hidden, and unlocks them so they can be moved
        public void BringBack()
        {
            settings.TrySet("hidden", false);
            settings.TrySet("infoHidden", false);
            settings.TrySet("locked", false);
            ApplyHidden();
            SettingsChanged();
            OpenSettings();
        }

        void Hover()
        {
            var p = Cursor.Position;
            foreach (var w in windows.Values)
                w.SetHovered(settings.Bool("locked") && settings.Bool("fadeOnHover") && w.IsShown && w.Bounds.Contains(p));
        }

        void Every2s()
        {
            foreach (var w in windows.Values) if (w.IsShown) w.KeepOnTop();
            bool stale = lastState != null && (DateTime.UtcNow - lastSeen).TotalSeconds > 8;
            if (stale != wasStale) { wasStale = stale; Changed(); }
            if (current == "script" && !ScriptFresh) { current = ""; SendSystem(); Changed(); } // the userscript went quiet
        }

        /* ---------- The song, to the overlays ---------- */

        Dictionary<string, object> lastState;   // the latest state (with the lyrics), for windows that (re)load
        DateTime lastSeen = DateTime.MinValue;
        bool wasStale;

        void ShowState(Dictionary<string, object> state)
        {
            bool songChanged = lastState == null || lastState.Str("title") != state.Str("title");
            if (state.TryGetValue("lyrics", out var sent)) Log("sent lyrics (" + current + "): " + ((sent as Dictionary<string, object>).Str("credit") + (sent as Dictionary<string, object>).Str("message")) + " title=" + state.Str("title"));
            var keep = new Dictionary<string, object>(state);
            if (!keep.ContainsKey("lyrics") && lastState != null && lastState.TryGetValue("lyrics", out var old)) keep["lyrics"] = old;
            if (!keep.ContainsKey("cover") && lastState != null && lastState.TryGetValue("cover", out var pic)) keep["cover"] = pic;
            lastState = keep;
            lastSeen = DateTime.UtcNow;
            if (windows.TryGetValue("lyrics", out var ly)) ly.Post("state", Json.Write(state));
            if (windows.TryGetValue("info", out var info))
            {
                var light = new Dictionary<string, object>(state);
                light.Remove("lyrics");
                info.Post("state", Json.Write(light));
            }
            if (songChanged) Changed();
        }

        public void PageLoaded(OverlayWindow w)
        {
            w.Post("settings", Json.Write(settings.Values));
            if (lastState != null)
            {
                var s = new Dictionary<string, object>(lastState);
                if (w.Part == "info") s.Remove("lyrics");
                w.Post("state", Json.Write(s));
            }
            ApplyHidden();
        }

        /* ---------- Sources ---------- */

        DateTime scriptAt = DateTime.MinValue;
        bool scriptPlaying;
        object scriptVer;
        object scriptLyrics;
        string current = "";   // "script" | "system" | ""
        MediaState system;
        string systemKey = "", systemVer = "", systemSentVer = "", systemCover = "", systemSentCover = null;
        string systemTitle = "", systemArtist = "";
        readonly Dictionary<string, (Dictionary<string, object> lyrics, string title, string artist)> spicyBySong = new Dictionary<string, (Dictionary<string, object>, string, string)>();   // the names shown: tidied, or LRCLIB's once it knows the song
        int systemCount;
        Dictionary<string, object> systemLyrics;
        string[] systemPalette = new string[0];

        bool ScriptFresh => (DateTime.UtcNow - scriptAt).TotalMilliseconds < 2500;

        DateTime scriptPlayedAt = DateTime.MinValue, systemPlayedAt = DateTime.MinValue;   // when each last started playing
        bool systemWasPlaying;

        // SoundCloud (the userscript) or the player Windows reports: the one playing; when both or neither
        // are, the one that played last
        string Pick()
        {
            bool sysPlaying = system != null && system.Playing;
            if (sysPlaying && !systemWasPlaying) systemPlayedAt = DateTime.UtcNow; // started
            systemWasPlaying = sysPlaying;
            if (!ScriptFresh) return system != null ? "system" : "";
            if (system == null) return "script";
            if (scriptPlaying != sysPlaying) return scriptPlaying ? "script" : "system";
            if (SameSongInBrowser()) return "script"; // SoundCloud's own song, as the browser tells Windows: the userscript knows it better
            return scriptPlayedAt >= systemPlayedAt ? "script" : "system"; // the one started last
        }

        bool SameSongInBrowser()
        {
            if (system == null || scriptState == null || !Media.IsBrowser(system.App)) return false;
            string mine = Lyrics.Plain(scriptState.Str("title")), theirs = Lyrics.Plain(system.Title);
            if (!(mine.Length > 0 && theirs.Length > 0 && (mine.Contains(theirs) || theirs.Contains(mine)))) return false;
            // the same playback, not just the same name (SoundCloud's "KISS N TELL" upload and Spotify's in
            // another tab): Windows' position has to agree with the userscript's
            double scriptPos = scriptState.Num("pos") + (scriptState.Flag("playing") ? (Now - (long)scriptState.Num("at")) / 1000.0 : 0);
            return Math.Abs(SystemPos() - scriptPos) < 4;
        }

        // what the userscript posts to /state: { ver, at, title, artist, pos, playing, palette, cover, lyrics? };
        // the reply says which lyrics we hold, so it only sends them again when they change
        string FromUserscript(Dictionary<string, object> st)
        {
            if (st == null) return ScriptReply();
            if (st.Flag("playing") && (!scriptPlaying || !ScriptFresh)) scriptPlayedAt = DateTime.UtcNow; // started (or back after going quiet)
            scriptAt = DateTime.UtcNow;
            scriptState = st;
            scriptPlaying = st.Flag("playing");
            if (st.TryGetValue("lyrics", out var lyr) && lyr != null) { scriptVer = st.TryGetValue("ver", out var v) ? v : null; scriptLyrics = lyr; }
            if (Pick() == "script")
            {
                var output = new Dictionary<string, object>(st);
                if (current != "script" && !output.ContainsKey("lyrics") && scriptLyrics != null) output["lyrics"] = scriptLyrics; // switching back
                current = "script";
                ShowState(output);
            }
            return ScriptReply();
        }

        // the reply to the userscript: which lyrics we hold
        string ScriptReply() => Json.Write(new Dictionary<string, object> { ["ver"] = scriptVer });

        Dictionary<string, object> scriptState;

        // where the song Windows reports is now (it gives the position as of its last update)
        double SystemPos()
        {
            var s = system;
            long now = Now;
            double pos = s.Pos;
            if (s.Playing && s.At > 1000000000000 && s.At <= now + 1000) pos += (now - s.At) / 1000.0;
            return s.Dur > 0 ? Math.Min(pos, s.Dur) : pos;
        }

        void SendSystem()
        {
            if (Pick() != "system")
            {
                // nothing playing anywhere (and no userscript): clear what's shown, once
                if (current == "system" && system == null)
                {
                    current = "";
                    ShowState(new Dictionary<string, object> { ["ver"] = "none", ["at"] = Now, ["lyrics"] = new Dictionary<string, object> { ["message"] = "" } });
                }
                return;
            }
            var s = system;
            // Where the song is now. Windows gives the position as of its last update, and browsers only update it
            // when something happens (play, pause, seeking), so it is counted on to now here; the overlay page only
            // counts on for a few seconds by itself.
            long now = Now;
            double pos = s.Pos;
            if (s.Playing && s.At > 1000000000000 && s.At <= now + 1000) pos += (now - s.At) / 1000.0;
            if (s.Dur > 0) pos = Math.Min(pos, s.Dur);
            var output = new Dictionary<string, object>
            {
                ["ver"] = systemVer,
                ["at"] = now,
                ["title"] = systemTitle.Length > 0 ? systemTitle : s.Title,
                ["artist"] = systemTitle.Length > 0 ? systemArtist : s.Artist,
                ["pos"] = pos - Media.Delay(s), // YouTube's lyrics come 0.7 s later
                ["playing"] = s.Playing,
                ["palette"] = systemPalette
            };
            bool switched = current != "system";
            if (switched || systemSentVer != systemVer)
            {
                output["lyrics"] = (object)systemLyrics ?? new Dictionary<string, object> { ["message"] = "" };
                systemSentVer = systemVer;
            }
            // the picture only when it changes (it can be large)
            if (switched || systemSentCover != systemCover) { output["cover"] = systemCover; systemSentCover = systemCover; }
            current = "system";
            ShowState(output);
        }

        static long Now => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

        public static void Log(string text)
        {
            if (Environment.GetEnvironmentVariable("PRETZEL_LOG") != "1") return;
            try { System.IO.File.AppendAllText(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "pretzel-log.txt"), DateTime.Now.ToString("HH:mm:ss.fff") + " " + text + Environment.NewLine); } catch (Exception) { }
        }

        async void FromSystem(MediaState s)
        {
            if ((s == null) != (system == null)) Log(s == null ? "system: nothing" : "system: back " + s.Key);
            system = s;
            if (s != null && s.Key != systemKey) Log("new song: " + s.Key + " (was " + systemKey + ")");
            if (s != null && s.Key != systemKey)
            {
                // a new song: look up its lyrics, forget the last song's cover
                systemKey = s.Key;
                systemCover = "";
                systemPalette = new string[0];
                systemVer = "sys:" + (++systemCount);
                systemLyrics = new Dictionary<string, object> { ["message"] = "Looking for lyrics…" };
                (systemTitle, systemArtist) = Lyrics.Tidy(s.Title, s.Artist);
                string asked = s.Key;
                // a song seen this session (switched away and back): its Spicy lyrics straight away
                if (spicyBySong.TryGetValue(asked, out var kept))
                {
                    systemLyrics = kept.lyrics;
                    (systemTitle, systemArtist) = (kept.title, kept.artist);
                    SendSystem();
                    Changed();
                    return;
                }
                Changed();
                var found = await Lyrics.Find(s.Title, s.Artist, s.Dur);
                if (systemKey != asked) return;
                systemVer = "sys:" + (++systemCount);
                systemLyrics = found;
                Log("lrclib: " + (found.Str("credit") + found.Str("message")));
                if (found.Str("name").Length > 0) { systemTitle = found.Str("name"); systemArtist = found.Str("by"); }
                SendSystem();
                Changed();
                // then Spicy Lyrics, when there's a key: word-by-word timing replaces LRCLIB's. Signed in to
                // Spotify: first ask it for the exact track.
                if (account != null && account.SignedIn && Media.TimingKey(s) == "spotifyOffset") await PollSpotify(true);
                if (systemKey != asked || spicyBySong.ContainsKey(asked)) return;
                await UseSpicy(s);
                return;
            }
            SendSystem();
        }

        bool spicyBusy;
        async Task UseSpicy(MediaState s)
        {
            string asked = s.Key;
            spicyBusy = true;
            Dictionary<string, object> better;
            try { better = await FindSpicy(s.Title, s.Artist, s.Dur); } finally { spicyBusy = false; }
            if (better == null) return;
            spicyBySong[asked] = (better, systemTitle, systemArtist);
            if (spicyBySong.Count > 100) spicyBySong.Remove(spicyBySong.Keys.First());
            if (systemKey != asked) return;
            systemVer = "sys:" + (++systemCount);
            systemLyrics = better;
            Log("spicy: " + better.Str("credit"));
            SendSystem();
            Changed();
        }

        // Spotify's web player, as LiquidCloud reads it there: the exact track, which the name lookups can miss
        // (a new release ListenBrainz doesn't know yet). { id, title, artist }
        string pageSpotifyId = "", pageSpotifyTitle = "", pageSpotifyTried = "";
        DateTime pageSpotifyAt = DateTime.MinValue;

        // the Spotify window: made on the first sign-in, and at startup when signed in before
        async Task StartSpotify()
        {
            if (account != null || env == null) return;
            account = new SpotifyWindow(icon, Changed);
            account.SignedInChanged += () =>
            {
                if (settings.Bool("spotifySignedIn") != account.SignedIn) { settings.TrySet("spotifySignedIn", account.SignedIn); SettingsChanged(); }
                if (account.SignedIn) { var _ = PollSpotify(); }
            };
            try { await account.Start(env); } catch (Exception) { }
        }

        async void SpotifySignIn()
        {
            await StartSpotify();
            account?.SignIn();
        }

        string pageSpotifySource = "";
        bool polling;

        // signed in to Spotify: what's playing on the account (every 5 s, and when a song starts)
        async Task PollSpotify(bool songStarted = false)
        {
            if (account == null || !account.SignedIn || polling) return;
            var s = system;
            if (s == null || Media.TimingKey(s) != "spotifyOffset") return; // only while Spotify plays here
            polling = true;
            try
            {
                var now = await account.NowPlaying(songStarted);
                if (now != null) TakeSpotifyId(now.Value.id, now.Value.name, "your Spotify account", !songStarted);
            }
            finally { polling = false; }
        }

        string FromSpotifyPage(Dictionary<string, object> m)
        {
            TakeSpotifyId(m.Str("id"), m.Str("title"), "Spotify's web player", true);
            return "{}";
        }

        void TakeSpotifyId(string id, string title, string source, bool retry)
        {
            if (id == null || id.Length != 22) return;
            pageSpotifyId = id;
            pageSpotifyTitle = title;
            pageSpotifySource = source;
            pageSpotifyAt = DateTime.UtcNow;
            if (!retry) return;
            // it can arrive after the song's lookup gave up: ask Spicy again with it, once
            var s = system;
            if (s != null && s.Key == systemKey && !spicyBySong.ContainsKey(s.Key) && !spicyBusy && pageSpotifyTried != s.Key + "|" + id
                && PageSpotifyId(s.Title) != null && settings.Text("spicyKey").Trim().Length > 0)
            {
                pageSpotifyTried = s.Key + "|" + id;
                var _ = UseSpicy(s);
            }
        }

        string PageSpotifyId(string title)
        {
            if (pageSpotifyId.Length != 22 || (DateTime.UtcNow - pageSpotifyAt).TotalMinutes > 10) return null;
            string a = Lyrics.Plain(pageSpotifyTitle), b = Lyrics.Plain(title);
            return a.Length > 0 && b.Length > 0 && (a == b || a.Contains(b) || b.Contains(a)) ? pageSpotifyId : null;
        }

        async Task<Dictionary<string, object>> FindSpicy(string title, string artist, double dur)
        {
            string key = settings.Text("spicyKey").Trim();
            if (key.Length == 0) { spicyStatus = ""; return null; }
            string fromPage = PageSpotifyId(title);
            (List<string> ids, string source, bool saved)? match = null;
            if (fromPage != null) match = (new List<string> { fromPage }, pageSpotifySource, false);
            // signed in to Spotify: its own search (YouTube and other players)
            if (match == null && account != null && account.SignedIn)
            {
                var (t, a) = Lyrics.Tidy(title, artist);
                var ids = await account.Search(t, a, dur);
                if ((ids == null || ids.Count == 0) && (t != Lyrics.CleanTitle(title) || a != Lyrics.CleanArtist(artist))) ids = await account.Search(Lyrics.CleanTitle(title), "", dur);
                if (ids != null && ids.Count > 0) match = (ids.Take(3).ToList(), "Spotify search", false);
            }
            if (match == null) match = await spicy.SpotifyIds(title, artist, dur);
            if (match == null) { spicyStatus = "Last song: no Spotify match found, so Spicy Lyrics couldn't be asked."; Changed(); return null; }
            foreach (var id in match.Value.ids)
            {
                var (status, lyrics) = await AskSpicy(id, key);
                if (status == 404) continue;
                if (status == 0)
                {
                    spicyStatus = "Last song: Spicy Lyrics refused. Check the key, and that https://app.pretzel is an allowed website for it.";
                    Changed();
                    return null;
                }
                if (status != 200) { spicyStatus = "Last song: Spicy Lyrics answered " + status + "."; Changed(); return null; }
                if (lyrics is Dictionary<string, object> found && found.Flag("synced"))
                {
                    if (!match.Value.saved) spicy.Remember(title, artist, id);
                    spicyStatus = "Last song: from Spicy Lyrics (matched via " + match.Value.source + ").";
                    Changed();
                    return found;
                }
            }
            spicyStatus = "Last song: matched via " + match.Value.source + ", but Spicy Lyrics has no synced lyrics for it.";
            Changed();
            return null;
        }

        // asks the lyrics page to make the request (web/spicy.js)
        Task<(int status, object lyrics)> AskSpicy(string id, string key)
        {
            if (!windows.TryGetValue("lyrics", out var page) || !page.Ready) return Task.FromResult((0, (object)null));
            int req = ++spicyRequests;
            var wait = new TaskCompletionSource<(int, object)>();
            spicyWaiting[req] = wait;
            page.Post("spicy", Json.Write(new Dictionary<string, object> { ["req"] = req, ["id"] = id, ["key"] = key }));
            var timeout = new Timer { Interval = 15000 };
            timeout.Tick += (s, e) => { timeout.Dispose(); if (spicyWaiting.Remove(req)) wait.TrySetResult((0, null)); };
            timeout.Start();
            return wait.Task;
        }

        public void FromOverlayPage(string json)
        {
            Dictionary<string, object> m;
            try { m = Json.ReadObject(json); } catch (Exception) { return; }
            if (m == null) return;
            if (m.Str("type") != "spicy") return;
            int req = (int)m.Num("req");
            if (!spicyWaiting.TryGetValue(req, out var wait)) return;
            spicyWaiting.Remove(req);
            wait.TrySetResult(((int)m.Num("status"), m.TryGetValue("lyrics", out var l) ? l : null));
        }

        void FromSystemCover(string dataUrl, string key)
        {
            if (key != systemKey) return; // a late picture of the previous song
            systemCover = dataUrl;
            try { systemPalette = Palette.FromDataUrl(dataUrl); } catch (Exception) { systemPalette = new string[0]; }
            SendSystem();
            Changed();
        }

        Dictionary<string, object> SourceInfo()
        {
            if (current == "script" && ScriptFresh) return new Dictionary<string, object> { ["player"] = "SoundCloud", ["via"] = "LiquidCloud userscript" };
            if (current == "system" && system != null)
            {
                var l = systemLyrics ?? new Dictionary<string, object>();
                return new Dictionary<string, object> { ["player"] = Media.IsBrowser(system.App) && Media.TimingKey(system) == "spotifyOffset" ? "Spotify in " + Media.AppName(system.App) : Media.AppName(system.App), ["via"] = l.Flag("synced") ? l.Str("credit") : l.Str("message") };
            }
            return null;
        }

        Dictionary<string, object> Song()
        {
            if (lastState == null || wasStale || lastState.Str("title").Length == 0) return null;
            return new Dictionary<string, object> { ["title"] = lastState.Str("title"), ["artist"] = lastState.Str("artist"), ["cover"] = lastState.Str("cover") };
        }

        /* ---------- Settings window ---------- */

        string SettingsData() => Json.Write(new Dictionary<string, object>
        {
            ["settings"] = settings.Values, ["song"] = Song(), ["source"] = SourceInfo(), ["version"] = Version, ["spicyStatus"] = spicyStatus,
            ["spotify"] = new Dictionary<string, object> { ["signedIn"] = account != null && account.SignedIn, ["status"] = account?.Status ?? "" }
        });

        void OpenSettings()
        {
            if (env == null) return;
            if (settingsWindow != null && !settingsWindow.IsDisposed)
            {
                if (settingsWindow.WindowState == FormWindowState.Minimized) settingsWindow.WindowState = FormWindowState.Normal;
                settingsWindow.Show();
                settingsWindow.Activate();
                return;
            }
            settingsWindow = new SettingsWindow(this, icon);
            settingsWindow.FormClosed += (s, e) => settingsWindow = null;
            settingsWindow.Show();
            settingsWindow.Activate();
            settingsWindow.Start(env, Host + "settings.html", SettingsShim);
        }

        // a message from the settings page; returns the reply to post back, if any
        public string FromSettingsPage(string json)
        {
            Dictionary<string, object> m;
            try { m = Json.ReadObject(json); } catch (Exception) { return null; }
            if (m == null) return null;
            switch (m.Str("type"))
            {
                case "get":
                    return "{\"channel\":\"reply\",\"id\":" + Json.Write(m.TryGetValue("id", out var id) ? id : null) + ",\"value\":" + SettingsData() + "}";
                case "set":
                    if (m.TryGetValue("patch", out var p) && p is Dictionary<string, object> patch) Apply(patch);
                    return null;
                case "action":
                    switch (m.Str("name"))
                    {
                        case "resetPositions": ResetPositions(); break;
                        case "openUserscript": try { Process.Start(UserscriptPage); } catch (Exception) { } break;
                        case "spotifySignIn": SpotifySignIn(); break;
                        case "spotifySignOut": account?.SignOut(); Changed(); break;
                        case "openFolder": try { Process.Start("explorer.exe", "\"" + dataFolder + "\""); } catch (Exception) { } break;
                        case "quit": Quit(); break;
                    }
                    return null;
            }
            return null;
        }

        void Apply(Dictionary<string, object> patch)
        {
            bool fit = false, hidden = false, lockChanged = false;
            foreach (var pair in patch)
            {
                if (!settings.TrySet(pair.Key, pair.Value)) continue;
                switch (pair.Key)
                {
                    case "lines": case "fontSize": fit = true; break;
                    case "showCover": case "showTitle": case "showArtist": case "hidden": case "infoHidden": hidden = true; break;
                    case "locked": lockChanged = true; break;
                    case "startWithWindows": ApplyLogin(); break;
                    case "spicyKey": spicyStatus = ""; break;
                }
            }
            if (fit) FitHeight();
            if (hidden) ApplyHidden();
            if (lockChanged) ApplyLock();
            SettingsChanged();
        }

        void SettingsChanged()
        {
            string json = Json.Write(settings.Values);
            foreach (var w in windows.Values) w.Post("settings", json);
            Changed();
        }

        /* ---------- Tray ---------- */

        Timer changeTimer;
        // songs, sources and settings can change several times in a moment: redraw the menu and window once
        void Changed()
        {
            if (changeTimer == null)
            {
                changeTimer = new Timer { Interval = 50 };
                changeTimer.Tick += (s, e) =>
                {
                    changeTimer.Stop();
                    BuildMenu();
                    if (settingsWindow != null && !settingsWindow.IsDisposed) settingsWindow.Push(SettingsData());
                };
            }
            changeTimer.Stop();
            changeTimer.Start();
        }

        void BuildMenu()
        {
            var song = Song();
            var source = SourceInfo();
            string playing = song != null ? song.Str("title") + (song.Str("artist").Length > 0 ? " — " + song.Str("artist") : "") : null;
            var menu = new ContextMenuStrip();
            var status = new ToolStripMenuItem(playing != null ? Short(playing, 60) + (source != null ? " (" + source.Str("player") + ")" : "") : "Nothing playing") { Enabled = false };
            menu.Items.Add(status);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Settings…", null, (s, e) => OpenSettings());
            menu.Items.Add(new ToolStripMenuItem("Lock in place (clicks pass through)", null, (s, e) => ToggleLock()) { Checked = settings.Bool("locked"), ShortcutKeyDisplayString = "Ctrl+Alt+L" });
            menu.Items.Add(new ToolStripMenuItem("Hide both", null, (s, e) => ToggleHidden()) { Checked = settings.Bool("hidden") && settings.Bool("infoHidden"), ShortcutKeyDisplayString = "Ctrl+Alt+H" });
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Quit", null, (s, e) => Quit());
            var old = tray.ContextMenuStrip;
            tray.ContextMenuStrip = menu;
            old?.Dispose();
            tray.Text = Short(playing != null ? Name + " — " + playing : Name, 63);
        }

        static string Short(string s, int max) => s.Length <= max ? s : s.Substring(0, max - 1) + "…";

        /* ---------- Start with Windows ---------- */

        void ApplyLogin()
        {
            if (test) return;
            try
            {
                using (var run = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", true))
                {
                    if (settings.Bool("startWithWindows")) run.SetValue(Name, "\"" + Application.ExecutablePath + "\"");
                    else if (run.GetValue(Name) != null) run.DeleteValue(Name, false);
                }
            }
            catch (Exception) { }
        }

        public void Quit()
        {
            if (Quitting) return;
            Quitting = true;
            settings.Flush();
            tray.Visible = false;
            hotkeys.Dispose();
            foreach (var w in windows.Values) w.Close();
            settingsWindow?.Close();
            account?.Shutdown();
            ExitThread();
        }
    }

    // receives Ctrl+Alt+L / Ctrl+Alt+H from anywhere
    class HotkeyWindow : NativeWindow, IDisposable
    {
        public event Action<int> Pressed;
        readonly List<int> ids = new List<int>();

        public HotkeyWindow() { CreateHandle(new CreateParams()); }

        public void Register(int id, char key)
        {
            if (Native.RegisterHotKey(Handle, id, 0x1 | 0x2 | 0x4000 /* Alt, Ctrl, no repeat */, key)) ids.Add(id);
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == Native.WM_HOTKEY) Pressed?.Invoke(m.WParam.ToInt32());
            base.WndProc(ref m);
        }

        public void Dispose()
        {
            foreach (var id in ids) Native.UnregisterHotKey(Handle, id);
            DestroyHandle();
        }
    }
}
