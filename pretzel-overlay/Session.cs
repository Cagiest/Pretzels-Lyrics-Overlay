// Listen together: one person hosts a session, friends join with its code, and each hears the same song at the
// same moment on their own platform (Spotify, YouTube or SoundCloud).
//
// The connection is peer to peer (WebRTC, in the lyrics page: web/session.js). PeerJS's free public service is
// only used to introduce the two computers (and as a relay when a network blocks direct links); what's playing
// goes straight between them. The host sends its song and position about once a second.
//
// The joining side: the song is found on the chosen platform (Spotify: the same matching as Spicy Lyrics uses;
// YouTube: the top result of a search; SoundCloud: the LiquidCloud userscript searches), opened there, and kept in time
// through Windows' media controls (play, pause, jump to a position), or through the LiquidCloud userscript for
// SoundCloud. Nothing is controlled unless the song playing here is the host's.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace Pretzel
{
    // what's playing, as one side sees it: position in seconds as of At (ms since 1970)
    class Playback
    {
        public string Title = "", Artist = "", Url = "", Kind = "other";
        public double Dur, Pos;
        public long At;
        public bool Playing;
        public double PosNow(long now) => Playing ? Pos + Math.Max(0, now - At) / 1000.0 : Pos;
    }

    class Session
    {
        public const string Prefix = "pretzel-lyrics-overlay-"; // the PeerJS id is this plus the code

        readonly Func<Playback> hostNow;                    // what this computer plays (for hosting)
        readonly Func<string, Playback> mine;               // what this computer plays, from the platform's source
        readonly Action<string> toPage;                     // posts to web/session.js
        readonly Media media;
        readonly Settings settings;
        readonly Spicy spicy;
        readonly Action changed;
        static readonly HttpClient http = MakeClient();

        public string Mode { get; private set; } = "";      // "" | "hosting" | "joining"
        public string Code { get; private set; } = "";
        public int Listeners { get; private set; }
        public string Status { get; private set; } = "";
        bool connected;                                     // joining: linked to the host

        public Session(Func<Playback> hostNow, Func<string, Playback> mine, Action<string> toPage, Media media, Settings settings, Spicy spicy, Action changed)
        {
            this.hostNow = hostNow; this.mine = mine; this.toPage = toPage; this.media = media;
            this.settings = settings; this.spicy = spicy; this.changed = changed;
        }

        static HttpClient MakeClient()
        {
            System.Net.ServicePointManager.SecurityProtocol |= System.Net.SecurityProtocolType.Tls12;
            var client = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
            client.DefaultRequestHeaders.UserAgent.ParseAdd("PretzelsLyricsOverlay/" + App.Version + " (https://github.com/Cagiest/LiquidCloud)");
            return client;
        }

        static long Now => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

        void Say(string status) { Status = status; changed(); }

        /* ---------- Starting and stopping ---------- */

        static string NewCode()
        {
            const string letters = "abcdefghjkmnpqrstuvwxyz23456789"; // nothing that reads like another (0/o, 1/l/i)
            var random = new Random();
            return new string(Enumerable.Range(0, 6).Select(_ => letters[random.Next(letters.Length)]).ToArray());
        }

        public void Host()
        {
            Stop(false);
            Mode = "hosting";
            Code = NewCode();
            Listeners = 0;
            toPage(Json.Write(new Dictionary<string, object> { ["cmd"] = "host", ["id"] = Prefix + Code }));
            Say("Starting…");
        }

        public void Join(string code)
        {
            code = new string((code ?? "").ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray());
            if (code.Length < 4) { Say("Type the code your friend sees under Listen together."); return; }
            Stop(false);
            Mode = "joining";
            Code = code;
            toPage(Json.Write(new Dictionary<string, object> { ["cmd"] = "join", ["id"] = Prefix + code }));
            Say("Connecting…");
        }

        public void Stop(bool tell = true)
        {
            if (Mode.Length > 0) toPage(Json.Write(new Dictionary<string, object> { ["cmd"] = "stop" }));
            Mode = ""; Code = ""; Listeners = 0; connected = false;
            host = null; hostSong = ""; opened = null; ScriptCommand = null;
            if (tell) Say("");
        }

        /* ---------- From web/session.js ---------- */

        public void FromPage(Dictionary<string, object> m)
        {
            switch (m.Str("event"))
            {
                case "open":    // hosting: the code is ready to share
                    if (Mode == "hosting") { Say("Share your code. Friends join under Listen together."); SendState(); }
                    break;
                case "taken":   // that code is in use somewhere: pick another
                    if (Mode == "hosting") Host();
                    break;
                case "peers":
                    Listeners = (int)m.Num("count");
                    changed();
                    break;
                case "joined":
                    connected = true;
                    Say("Connected. Waiting for the host's song…");
                    break;
                case "left":
                    connected = false;
                    if (Mode == "joining") Say("The host's session ended or the connection dropped. Trying again…");
                    break;
                case "unavailable":
                    if (Mode == "joining") Say("No session with that code right now (or the host is offline). Trying again…");
                    break;
                case "error":
                    if (Mode.Length > 0) Say("Connection problem: " + m.Str("message") + ". Trying again…");
                    break;
                case "data":
                    if (Mode == "joining" && m.TryGetValue("data", out var d) && d is Dictionary<string, object> state) FromHost(state);
                    break;
            }
        }

        /* ---------- Hosting: send what's playing ---------- */

        // about once a second (App's timer), and when the song changes
        public void Tick()
        {
            if (Mode == "hosting") SendState();
            else if (Mode == "joining") Follow();
        }

        void SendState()
        {
            var p = hostNow();
            long now = Now;
            var data = p == null || p.Title.Length == 0
                ? new Dictionary<string, object> { ["t"] = "state", ["title"] = "" }
                : new Dictionary<string, object>
                {
                    ["t"] = "state", ["title"] = p.Title, ["artist"] = p.Artist, ["dur"] = p.Dur, ["pos"] = p.PosNow(now),
                    ["playing"] = p.Playing, ["url"] = p.Url, ["kind"] = p.Kind
                };
            toPage(Json.Write(new Dictionary<string, object> { ["cmd"] = "send", ["data"] = data }));
        }

        /* ---------- Joining: follow the host ---------- */

        Playback host;              // the host's song, its position as of when it arrived here
        string hostSong = "";       // which song that is (plain title + artist)
        Target opened;              // where we sent it on this computer
        long openedAt, seekedAt, toggledAt;

        class Target { public string Platform, Url, Id, Title, Artist, Search; }

        // the LiquidCloud userscript's next instruction (SoundCloud): { id, url, pos, at, playing }; read by App
        public Dictionary<string, object> ScriptCommand { get; private set; }

        static string Plain(string s) => Lyrics.Plain(s);

        static string SongKey(string title, string artist)
        {
            var (t, a) = Lyrics.Tidy(title, artist);
            return Plain(t) + "|" + Plain(a);
        }

        void FromHost(Dictionary<string, object> s)
        {
            if (s.Str("t") != "state") return;
            if (s.Str("title").Length == 0) { host = null; Say("Connected. The host isn't playing anything right now."); return; }
            host = new Playback
            {
                Title = s.Str("title"), Artist = s.Str("artist"), Dur = s.Num("dur"), Pos = s.Num("pos"), At = Now,
                Playing = s.Flag("playing"), Url = s.Str("url"), Kind = s.Str("kind")
            };
            string key = SongKey(host.Title, host.Artist);
            if (key != hostSong)
            {
                hostSong = key;
                opened = null;
                ScriptCommand = null;
                Open(host, key);
            }
            Follow();
        }

        string Platform => settings.Text("sessionPlatform");
        static string PlatformName(string p) => p == "youtube" ? "YouTube" : p == "soundcloud" ? "SoundCloud" : "Spotify";

        // find the host's song on this person's platform and start it there
        async void Open(Playback song, string key)
        {
            string platform = Platform;
            Say("Finding " + song.Title + " on " + PlatformName(platform) + "…");
            Target target = null;
            string problem = null;
            try { target = await Find(song, platform); } catch (Exception e) { problem = e.GetBaseException().Message; }
            if (key != hostSong || Mode != "joining") return; // the host moved on meanwhile
            if (target == null)
            {
                Say(problem != null
                    ? "Couldn't look for " + song.Title + " on " + PlatformName(platform) + " (" + problem + "). Waiting for the next song."
                    : song.Title + " — " + song.Artist + " isn't on " + PlatformName(platform) + " (or couldn't be found). Waiting for the next song.");
                return;
            }
            opened = target;
            openedAt = Now;
            seekedAt = 0;
            double at = host != null ? host.PosNow(Now) : 0;
            if (Program.Test && Environment.GetEnvironmentVariable("PRETZEL_DRYRUN") == "1")
            {
                // test copies: say what would open instead of opening it
                if (platform == "soundcloud") ScriptCommand = Command(target, at);
                Say("(dry run) would open " + (platform == "spotifyApp" ? "spotify:track:" + target.Id : target.Url ?? "a SoundCloud search for " + target.Search) + " at " + at.ToString("0.0", CultureInfo.InvariantCulture) + " s");
                return;
            }
            try
            {
                if (platform == "soundcloud")
                {
                    // the userscript finds and starts it in your SoundCloud tab; no tab lately: open SoundCloud for it
                    ScriptCommand = Command(target, at);
                    if (!scriptConnected()) Process.Start("https://soundcloud.com/");
                }
                else if (platform == "youtube") Process.Start(target.Url + (target.Url.Contains("?") ? "&" : "?") + "t=" + (int)Math.Max(0, at) + "s");
                else if (platform == "spotifyApp" && SpotifyAppInstalled()) Process.Start("spotify:track:" + target.Id);
                else Process.Start("https://open.spotify.com/track/" + target.Id);
            }
            catch (Exception) { }
            Say("Opening " + song.Title + " on " + PlatformName(platform) + "…");
        }

        public Func<bool> scriptConnected = () => false;

        Dictionary<string, object> Command(Target t, double pos) => new Dictionary<string, object>
        {
            ["id"] = hostSong, ["url"] = t.Url ?? "", ["search"] = t.Search ?? "", ["dur"] = host?.Dur ?? 0,
            ["title"] = t.Title ?? "", ["pos"] = pos, ["at"] = Now, ["playing"] = host == null || host.Playing
        };

        static bool SpotifyAppInstalled()
        {
            try { using (var k = Registry.ClassesRoot.OpenSubKey(@"spotify\shell\open\command")) return k != null; }
            catch (Exception) { return false; }
        }

        // keep this computer's player at the host's position: play/pause like the host, and jump when more than
        // 1.5 s apart (not more than once every 3 s, so a player that's still loading isn't hammered)
        void Follow()
        {
            if (Mode != "joining" || host == null || opened == null) return;
            long now = Now;
            double target = host.PosNow(now);
            if (Platform == "soundcloud")
            {
                ScriptCommand = Command(opened, target); // the userscript compares and corrects (it knows SoundCloud best)
                var sc = mine("soundcloud");
                bool there = sc != null && Matches(sc.Title, sc.Artist, opened.Title, host.Title);
                Say(there ? "Listening along: " + host.Title + " — " + host.Artist + " (on SoundCloud)"
                          : now - openedAt > 15000 ? "Sent " + host.Title + " to your SoundCloud tab. If it doesn't start, check LiquidCloud is updated (8.1 or newer)."
                          : "Starting " + host.Title + " in your SoundCloud tab…");
                return;
            }
            var me = mine(Platform);
            bool same = me != null && Matches(me.Title, me.Artist, opened.Title.Length > 0 ? opened.Title : host.Title, host.Title);
            if (!same)
            {
                if (now - openedAt > 10000) Say("Opened " + host.Title + " on " + PlatformName(Platform) + ". If it hasn't started, press play there and it'll catch up.");
                return;
            }
            if (me.Playing != host.Playing && now - toggledAt > 2500)
            {
                toggledAt = now;
                if (host.Playing) media.Play(); else media.Pause();
            }
            double drift = me.PosNow(now) - target;
            if (host.Playing && Math.Abs(drift) > 1.5 && now - seekedAt > 3000)
            {
                seekedAt = now;
                media.Seek(target + 0.25); // a little ahead: the jump itself takes a moment
            }
            Say("Listening along: " + host.Title + " — " + host.Artist + (Math.Abs(drift) <= 1.5 ? " (in sync)" : " (catching up)"));
        }

        // the song playing here is the host's: titles agree (one contains the other, tidied and simplified)
        static bool Matches(string myTitle, string myArtist, string theirTitle, string hostTitle)
        {
            string mineT = Plain(Lyrics.Tidy(myTitle, myArtist).title);
            foreach (var t in new[] { theirTitle, Lyrics.Tidy(hostTitle, "").title })
            {
                string p = Plain(t);
                if (p.Length > 0 && mineT.Length > 0 && (mineT.Contains(p) || p.Contains(mineT))) return true;
            }
            return false;
        }

        /* ---------- Finding the song on a platform ---------- */

        static readonly Dictionary<string, Target> found = new Dictionary<string, Target>();

        async Task<Target> Find(Playback song, string platform)
        {
            string cacheKey = platform + "|" + SongKey(song.Title, song.Artist);
            if (found.TryGetValue(cacheKey, out var known)) return known;
            var (title, artist) = Lyrics.Tidy(song.Title, song.Artist);
            Target result = null;
            if (platform == "soundcloud")
            {
                // the host's own SoundCloud link, else the userscript searches SoundCloud (it can use its API)
                result = song.Kind == "soundcloud" && !string.IsNullOrEmpty(song.Url)
                    ? new Target { Platform = platform, Url = song.Url }
                    : new Target { Platform = platform, Search = artist + " " + title };
            }
            else if (platform == "youtube")
            {
                string id = await YouTubeId(artist + " " + title);
                if (id != null) result = new Target { Platform = platform, Id = id, Url = "https://www.youtube.com/watch?v=" + id };
            }
            else
            {
                var match = await spicy.SpotifyIds(song.Title, song.Artist, song.Dur); // MusicBrainz, ListenBrainz, Apple
                if (match == null && (title != song.Title || artist != song.Artist)) match = await spicy.SpotifyIds(title, artist, song.Dur);
                if (match != null && match.Value.ids.Count > 0)
                    result = new Target { Platform = platform, Id = match.Value.ids[0], Url = "https://open.spotify.com/track/" + match.Value.ids[0] };
            }
            if (result != null)
            {
                result.Title = title;
                result.Artist = artist;
                found[cacheKey] = result;
                if (found.Count > 200) found.Remove(found.Keys.First());
            }
            return result;
        }

        // the top video of a YouTube search (read from the results page: no key needed)
        static async Task<string> YouTubeId(string query)
        {
            var res = await http.GetAsync("https://www.youtube.com/results?search_query=" + Uri.EscapeDataString(query));
            if (!res.IsSuccessStatusCode) throw new Exception("YouTube answered " + (int)res.StatusCode);
            string page = await res.Content.ReadAsStringAsync();
            var m = System.Text.RegularExpressions.Regex.Match(page, "\"videoRenderer\":{\"videoId\":\"([A-Za-z0-9_-]{11})\"");
            return m.Success ? m.Groups[1].Value : null;
        }

        /* ---------- For the settings page ---------- */

        public Dictionary<string, object> Info() => new Dictionary<string, object>
        {
            ["mode"] = Mode, ["code"] = Code, ["listeners"] = Listeners, ["status"] = Status, ["connected"] = connected
        };
    }
}
