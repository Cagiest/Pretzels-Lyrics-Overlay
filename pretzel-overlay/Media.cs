// What's playing in any app, from Windows' media controls (the same source as the volume flyout and lock screen):
// Spotify, browsers, Apple Music, Media Player, VLC, ... Polled four times a second on the UI thread.
using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows.Forms;
using Windows.Media.Control;

namespace Pretzel
{
    class MediaState
    {
        public string App, Title, Artist, Album, Key;
        public bool Playing;
        public double Pos, Dur;   // seconds
        public long At;          // when Windows last updated Pos (Unix ms)
    }

    class Media
    {
        public event Action<MediaState> State;          // null: nothing playing anywhere
        public event Action<string, string> Cover;      // data: URL, song key

        GlobalSystemMediaTransportControlsSessionManager manager;
        readonly Timer timer = new Timer { Interval = 250 };
        bool busy;
        GlobalSystemMediaTransportControlsSessionMediaProperties props;
        GlobalSystemMediaTransportControlsSession propsFor;
        DateTime propsAt = DateTime.MinValue;
        string lastCover = "", sentCover;
        DateTime coverUntil = DateTime.MinValue;
        bool reportedNone;

        public async void Start()
        {
            try { manager = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync(); }
            catch (Exception) { return; } // Windows without media controls: only the userscript works
            timer.Tick += async (s, e) => await Tick();
            timer.Start();
        }

        // Which player to follow. Windows' "current" one flips whenever any app touches media (a browser tab,
        // Discord, a notification sound), so: stay with the one we follow while it plays; otherwise one that's
        // playing (Windows' current first); otherwise Windows' current.
        string followed;
        // players that said "playing" with no song (the Photos app does): passed over for a while
        readonly System.Collections.Generic.Dictionary<string, DateTime> songless = new System.Collections.Generic.Dictionary<string, DateTime>();
        bool Songless(GlobalSystemMediaTransportControlsSession x) =>
            x != null && songless.TryGetValue(x.SourceAppUserModelId ?? "", out var until) && until > DateTime.UtcNow;

        GlobalSystemMediaTransportControlsSession Choose()
        {
            var current = manager.GetCurrentSession();
            if (Songless(current)) current = null;
            GlobalSystemMediaTransportControlsSession pick = null;
            try
            {
                var all = manager.GetSessions().Where(x => !Songless(x)).ToList();
                bool Playing(GlobalSystemMediaTransportControlsSession x)
                {
                    try { return x.GetPlaybackInfo().PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing; }
                    catch (Exception) { return false; }
                }
                pick = all.FirstOrDefault(x => x.SourceAppUserModelId == followed && Playing(x))
                    ?? (current != null && Playing(current) ? current : null)
                    ?? all.FirstOrDefault(Playing)
                    ?? all.FirstOrDefault(x => x.SourceAppUserModelId == followed)
                    ?? current
                    ?? all.FirstOrDefault();
            }
            catch (Exception) { }
            pick = pick ?? current;
            followed = pick?.SourceAppUserModelId;
            return pick;
        }

        // Listen together: control the player being followed (it's the one playing the song, checked by Session)
        GlobalSystemMediaTransportControlsSession following;
        public async void Play() { try { if (following != null) await following.TryPlayAsync(); } catch (Exception) { } }
        public async void Pause() { try { if (following != null) await following.TryPauseAsync(); } catch (Exception) { } }
        public async void Seek(double seconds)
        {
            try { if (following != null) await following.TryChangePlaybackPositionAsync(TimeSpan.FromSeconds(Math.Max(0, seconds)).Ticks); }
            catch (Exception) { }
        }

        async Task Tick()
        {
            if (busy) return;
            busy = true;
            try
            {
                var session = Choose();
                following = session;
                if (session == null)
                {
                    if (!reportedNone) { reportedNone = true; State?.Invoke(null); }
                    return;
                }
                bool refreshed = false;
                var timeline = session.GetTimelineProperties();
                var playback = session.GetPlaybackInfo();
                // the song's details change rarely: asked for once a second
                if (props == null || propsFor != session || (DateTime.UtcNow - propsAt).TotalMilliseconds > 1000)
                {
                    props = await session.TryGetMediaPropertiesAsync();
                    refreshed = true;
                    propsFor = session;
                    propsAt = DateTime.UtcNow;
                }
                if (props == null || string.IsNullOrEmpty(props.Title))
                {
                    // no song from this player: try the others from the next check
                    songless[session.SourceAppUserModelId ?? ""] = DateTime.UtcNow.AddSeconds(10);
                    if (followed == session.SourceAppUserModelId) followed = null;
                    if (!reportedNone) { reportedNone = true; State?.Invoke(null); }
                    return;
                }
                reportedNone = false;
                var state = new MediaState
                {
                    App = session.SourceAppUserModelId ?? "",
                    Title = props.Title ?? "",
                    Artist = props.Artist ?? "",
                    Album = props.AlbumTitle ?? "",
                    Playing = playback.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing,
                    Pos = timeline.Position.TotalSeconds,
                    Dur = (timeline.EndTime - timeline.StartTime).TotalSeconds,
                    At = timeline.LastUpdatedTime.ToUnixTimeMilliseconds()
                };
                state.Key = state.App + "|" + state.Title + "|" + state.Artist;
                State?.Invoke(state);

                // The picture: players (browsers especially) can update the song's name before its picture, so
                // it's read again with each refresh for the first seconds of a song, and sent when it differs.
                bool fresh = refreshed;
                if (state.Key != lastCover) { lastCover = state.Key; coverUntil = DateTime.UtcNow.AddSeconds(8); sentCover = null; fresh = true; }
                if (fresh && DateTime.UtcNow < coverUntil && props.Thumbnail != null)
                {
                    try
                    {
                        var stream = await props.Thumbnail.OpenReadAsync();
                        using (var read = stream.AsStreamForRead())
                        using (var memory = new MemoryStream())
                        {
                            await read.CopyToAsync(memory);
                            var bytes = memory.ToArray();
                            if (bytes.Length > 0)
                            {
                                string type = bytes.Length > 2 && bytes[0] == 0xFF && bytes[1] == 0xD8 ? "image/jpeg" : "image/png";
                                string url = "data:" + type + ";base64," + Convert.ToBase64String(bytes);
                                if (url != sentCover) { sentCover = url; Cover?.Invoke(url, state.Key); }
                            }
                        }
                    }
                    catch (Exception) { }
                }
            }
            catch (Exception) { props = null; }
            finally { busy = false; }
        }

        // a readable name for the app a song is playing in, from Windows' id for it
        // a web browser (YouTube and other sites); Windows doesn't say which site
        public static bool IsBrowser(string id) =>
            Regex.IsMatch(id ?? "", "opera|chrome|msedge|microsoftedge|firefox|mozilla|brave|vivaldi|youtube", RegexOptions.IgnoreCase);

        // which timing setting a song gets. Windows doesn't say which site a browser is playing, but Spotify's
        // web player gives the album name and YouTube doesn't.
        public static string TimingKey(MediaState s)
        {
            if (Regex.IsMatch(s.App ?? "", "spotify", RegexOptions.IgnoreCase)) return "spotifyOffset";
            if (IsBrowser(s.App)) return string.IsNullOrWhiteSpace(s.Album) ? "browserOffset" : "spotifyOffset";
            return "offset";
        }

        public static string AppName(string id)
        {
            var known = new[]
            {
                ("spotify", "Spotify"), ("opera.*gx", "Opera GX"), ("opera", "Opera"), ("chrome", "Chrome"),
                ("msedge|microsoftedge", "Edge"), ("firefox|mozilla", "Firefox"), ("brave", "Brave"), ("vivaldi", "Vivaldi"),
                ("applemusic|apple\\.music|itunes", "Apple Music"), ("zunemusic|media\\s*player", "Media Player"),
                ("vlc", "VLC"), ("foobar", "foobar2000"), ("tidal", "TIDAL"), ("deezer", "Deezer"), ("amazon", "Amazon Music"),
                ("youtube", "YouTube Music"), ("soundcloud", "SoundCloud"), ("discord", "Discord")
            };
            foreach (var (pattern, name) in known) if (Regex.IsMatch(id ?? "", pattern, RegexOptions.IgnoreCase)) return name;
            var parts = Regex.Replace(id ?? "", "\\.exe$", "", RegexOptions.IgnoreCase).Split(new[] { '\\', '.', '!' }, StringSplitOptions.RemoveEmptyEntries);
            return parts.Length > 0 ? parts[parts.Length - 1] : "a player";
        }
    }
}
