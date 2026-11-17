// Spicy Lyrics (optional; word-by-word timing, backing vocals) for songs from any player. Its API needs your own
// developer key and looks songs up by Spotify track id, so each song is matched to Spotify first (as the
// LiquidCloud userscript and iPhone app do): MusicBrainz recordings looked up on ListenBrainz, ListenBrainz by
// name, Apple's search + ListenBrainz, then Spotify links stored on MusicBrainz. Matches are remembered.
// The request itself is made from the lyrics overlay page (web/spicy.js), whose address is https://app.pretzel:
// the key only works from websites you allow for it.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace Pretzel
{
    class Spicy
    {
        static readonly HttpClient http = MakeClient();
        readonly string idsFile;
        readonly Dictionary<string, object> savedIds;
        readonly Dictionary<string, (List<string> ids, string source)> lookups = new Dictionary<string, (List<string>, string)>();
        DateTime musicBrainzNext = DateTime.MinValue; // MusicBrainz allows one request a second

        static HttpClient MakeClient()
        {
            System.Net.ServicePointManager.SecurityProtocol |= System.Net.SecurityProtocolType.Tls12;
            var client = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
            client.DefaultRequestHeaders.UserAgent.ParseAdd("PretzelsLyricsOverlay/" + App.Version + " ( https://github.com/Cagiest/LiquidCloud )");
            return client;
        }

        public Spicy(string dataFolder)
        {
            idsFile = Path.Combine(dataFolder, "spotify-ids.json");
            try { savedIds = Json.ReadObject(File.ReadAllText(idsFile)); } catch (Exception) { }
            if (savedIds == null) savedIds = new Dictionary<string, object>();
        }

        // ids to try for a song (best first), and how they were found; null when nothing matched
        public async Task<(List<string> ids, string source, bool saved)?> SpotifyIds(string title, string artist, double dur)
        {
            string key = artist + "|" + title;
            if (savedIds.TryGetValue(key, out var known) && known is string id && id.Length == 22) return (new List<string> { id }, "an earlier match", true);
            if (lookups.TryGetValue(key, out var found)) return (found.ids, found.source, false);
            var pairs = Pairs(title, artist);
            var recordings = new List<string>();
            var steps = new List<(string, Func<Task<List<string>>>)>
            {
                ("MusicBrainz", async () => { recordings = await MusicBrainzRecordings(pairs, dur); return await ListenBrainz("mbid", recordings.Select(r => new Dictionary<string, string> { ["recording_mbid"] = r }).ToList()); }),
                ("ListenBrainz", () => ListenBrainz("metadata", pairs.Select(p => new Dictionary<string, string> { ["artist_name"] = p.artist, ["release_name"] = "", ["track_name"] = p.title }).ToList())),
                ("Apple search", async () => await ListenBrainz("metadata", await AppleSearch(pairs, dur))),
                ("MusicBrainz", () => SpotifyLinksOnMusicBrainz(recordings))
            };
            foreach (var (source, step) in steps)
            {
                List<string> ids;
                try { ids = (await step()).Where(x => x.Length == 22).Distinct().Take(4).ToList(); } catch (Exception) { continue; }
                if (ids.Count > 0)
                {
                    lookups[key] = (ids, source);
                    return (ids, source, false);
                }
            }
            return null;
        }

        public void Remember(string title, string artist, string id)
        {
            savedIds[artist + "|" + title] = id;
            try { File.WriteAllText(idsFile, Json.Write(savedIds)); } catch (Exception) { }
        }

        static List<(string title, string artist)> Pairs(string title, string artist)
        {
            var list = new List<(string, string)> { (Lyrics.CleanTitle(title), Lyrics.CleanArtist(artist)) };
            var dash = Regex.Split(Lyrics.CleanTitle(title), @"\s+[-–—]\s+");
            if (dash.Length == 2) list.Add((dash[1], dash[0]));
            return list.Where(p => p.Item1.Length > 0 && p.Item2.Length > 0).ToList();
        }

        async Task<Dictionary<string, object>> MusicBrainz(string url)
        {
            for (int attempt = 0; attempt < 3; attempt++)
            {
                var wait = musicBrainzNext - DateTime.UtcNow;
                if (wait > TimeSpan.Zero) await Task.Delay(wait);
                musicBrainzNext = DateTime.UtcNow.AddMilliseconds(1100);
                var res = await http.GetAsync(url);
                if ((int)res.StatusCode == 200) return Json.ReadObject(await res.Content.ReadAsStringAsync());
                if ((int)res.StatusCode != 503) return null;
                await Task.Delay(2000 * (attempt + 1)); // "slow down"
            }
            return null;
        }

        // recordings with this title and artist that are the same length as what's playing
        async Task<List<string>> MusicBrainzRecordings(List<(string title, string artist)> pairs, double dur)
        {
            string Quote(string s) => "\"" + Regex.Replace(s, "[\"\\\\]", " ") + "\"";
            foreach (var (title, artist) in pairs)
            {
                string query = "recording:" + Quote(title) + " AND artist:" + Quote(artist);
                var found = await MusicBrainz("https://musicbrainz.org/ws/2/recording?fmt=json&limit=8&query=" + Uri.EscapeDataString(query));
                var ids = (found?["recordings"] as object[] ?? new object[0]).OfType<Dictionary<string, object>>()
                    .Where(r => dur <= 0 || !r.ContainsKey("length") || r["length"] == null || Math.Abs(r.Num("length") / 1000 - dur) <= 4)
                    .Take(4).Select(r => r.Str("id")).ToList();
                if (ids.Count > 0) return ids;
            }
            return new List<string>();
        }

        async Task<List<string>> SpotifyLinksOnMusicBrainz(List<string> recordings)
        {
            foreach (var id in recordings)
            {
                var detail = await MusicBrainz("https://musicbrainz.org/ws/2/recording/" + id + "?fmt=json&inc=url-rels");
                foreach (var rel in (detail?["relations"] as object[] ?? new object[0]).OfType<Dictionary<string, object>>())
                {
                    var m = Regex.Match((rel["url"] as Dictionary<string, object>).Str("resource"), @"open\.spotify\.com/track/([A-Za-z0-9]{22})");
                    if (m.Success) return new List<string> { m.Groups[1].Value };
                }
            }
            return new List<string>();
        }

        // ListenBrainz keeps a table of which Spotify tracks are which songs
        static async Task<List<string>> ListenBrainz(string kind, List<Dictionary<string, string>> rows)
        {
            if (rows.Count == 0) return new List<string>();
            var res = await http.PostAsync("https://labs.api.listenbrainz.org/spotify-id-from-" + kind + "/json",
                new StringContent(Json.Write(rows), Encoding.UTF8, "application/json"));
            if (!res.IsSuccessStatusCode) return new List<string>();
            var list = Json.Read(await res.Content.ReadAsStringAsync()) as object[] ?? new object[0];
            return list.OfType<Dictionary<string, object>>()
                .SelectMany(r => (r.TryGetValue("spotify_track_ids", out var ids) ? ids as object[] : null) ?? new object[0])
                .Select(x => Convert.ToString(x, CultureInfo.InvariantCulture)).Where(x => !string.IsNullOrEmpty(x)).ToList();
        }

        // Apple's song search forgives spelling and stage names; its hit gives the official names to ask ListenBrainz with
        static async Task<List<Dictionary<string, string>>> AppleSearch(List<(string title, string artist)> pairs, double dur)
        {
            string Plain(string s)
            {
                var b = new StringBuilder();
                foreach (char c in (s ?? "").ToLowerInvariant().Normalize(NormalizationForm.FormKD)) if (char.IsLetterOrDigit(c)) b.Append(c);
                return b.ToString();
            }
            foreach (var (title, artist) in pairs)
            {
                var res = await http.GetAsync("https://itunes.apple.com/search?entity=song&limit=8&term=" + Uri.EscapeDataString(artist + " " + title));
                if (!res.IsSuccessStatusCode) continue;
                var j = Json.ReadObject(await res.Content.ReadAsStringAsync());
                string want = Plain(title);
                var hit = (j?["results"] as object[] ?? new object[0]).OfType<Dictionary<string, object>>().FirstOrDefault(r =>
                {
                    string got = Plain(r.Str("trackName"));
                    if (got.Length == 0 || !(got == want || (want.Length > 3 && (got.Contains(want) || want.Contains(got))))) return false;
                    if (dur > 0 && r.ContainsKey("trackTimeMillis")) return Math.Abs(r.Num("trackTimeMillis") / 1000 - dur) <= 4;
                    return Plain(r.Str("artistName")).Contains(Plain(artist));
                });
                if (hit != null)
                    return new List<Dictionary<string, string>>
                    {
                        new Dictionary<string, string> { ["artist_name"] = hit.Str("artistName"), ["release_name"] = hit.Str("collectionName"), ["track_name"] = hit.Str("trackName") },
                        new Dictionary<string, string> { ["artist_name"] = hit.Str("artistName"), ["release_name"] = "", ["track_name"] = hit.Str("trackName") }
                    };
            }
            return new List<Dictionary<string, string>>();
        }
    }
}
