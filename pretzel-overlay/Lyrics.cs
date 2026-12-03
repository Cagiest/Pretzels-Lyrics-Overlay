// Synced lyrics for a song from any player, from LRCLIB (lrclib.net: free, open, no key). Lines come with times;
// words get estimated times (spread over the line by length, as the LiquidCloud userscript does for LRCLIB), so
// they light up one by one. The result is in the overlay page's format: { synced, lines, credit } or { message }.
// (On SoundCloud with the LiquidCloud userscript, the userscript sends better ones: Spicy Lyrics, word timing.)
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace Pretzel
{
    static class Lyrics
    {
        static readonly HttpClient http = MakeClient();
        static readonly Dictionary<string, Dictionary<string, object>> cache = new Dictionary<string, Dictionary<string, object>>();

        static HttpClient MakeClient()
        {
            System.Net.ServicePointManager.SecurityProtocol |= System.Net.SecurityProtocolType.Tls12;
            var client = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
            client.DefaultRequestHeaders.UserAgent.ParseAdd("PretzelsLyricsOverlay/" + App.Version + " (https://github.com/Cagiest/LiquidCloud)");
            return client;
        }

        // "Artist - Title (Official Video) [4K]" and similar, as video sites and uploads name songs
        public static string CleanTitle(string title)
        {
            string t = Regex.Replace(title ?? "", @"\s*[(\[](?:official|lyric|lyrics|audio|video|music video|visuali[sz]er|hd|hq|4k|explicit|clean|out now|free download|prod\.?[^)\]]*|remaster(?:ed)?[^)\]]*)[^)\]]*[)\]]", "", RegexOptions.IgnoreCase);
            t = Regex.Replace(t, @"\s*-\s*(?:remaster(?:ed)?(?:\s+\d{4})?|\d{4}\s+remaster(?:ed)?|single version|radio edit)\s*$", "", RegexOptions.IgnoreCase);
            return Regex.Replace(t, @"\s+", " ").Trim();
        }

        public static string CleanArtist(string artist)
        {
            string a = Regex.Replace(artist ?? "", @"\s*-\s*topic$", "", RegexOptions.IgnoreCase); // YouTube's auto channels
            return Regex.Replace(a, @"\s*(?:vevo|official)$", "", RegexOptions.IgnoreCase).Trim();
        }

        // A tidier name to show before (or without) a lyrics match: the clutter taken off, and "Artist - Title"
        // split when the part before the dash is the artist (as on YouTube: "brakence - body" by brakenceVEVO).
        public static (string title, string artist) Tidy(string title, string artist)
        {
            string t = CleanTitle(title), a = CleanArtist(artist);
            var dash = Regex.Split(t, @"\s+[-–—]\s+");
            if (dash.Length == 2 && Plain(dash[0]).Length > 0 && Plain(a).Length > 0
                && (Plain(a).Contains(Plain(dash[0])) || Plain(dash[0]).Contains(Plain(a))))
                return (dash[1], dash[0]);
            // "Title - Artist", as some SoundCloud uploads name songs ("Absence - Rio Romeo" by Rio Romeo)
            if (dash.Length == 2 && Plain(dash[1]).Length > 0 && Plain(a).Length > 0
                && (Plain(a).Contains(Plain(dash[1])) || Plain(dash[1]).Contains(Plain(a))))
                return (dash[0], dash[1]);
            return (t.Length > 0 ? t : title ?? "", a.Length > 0 ? a : artist ?? "");
        }

        // the names to try: as given, then "Artist - Title" split out of the title, then without "feat." parts
        static List<(string title, string artist)> Candidates(string title, string artist)
        {
            var list = new List<(string, string)> { (CleanTitle(title), CleanArtist(artist)) };
            var dash = Regex.Split(CleanTitle(title), @"\s+[-–—]\s+");
            if (dash.Length == 2) { list.Add((dash[1], dash[0])); list.Add((dash[0], dash[1])); } // "Artist - Title", or "Title - Artist"
            // several artists ("Leslie Odom Jr., Anthony Ramos, …, Original Broadway Cast of Hamilton"): the first alone too
            foreach (var (t, a) in list.ToList())
            {
                var many = Artists(a);
                if (many.Count > 1) list.Add((t, many[0]));
            }
            foreach (var (t, a) in list.ToList())
            {
                string plain = Regex.Replace(t, @"\s*[(\[]?(?:feat|ft|with)\.?\s[^)\]]*[)\]]?", "", RegexOptions.IgnoreCase).Trim();
                if (plain.Length > 0 && plain != t) list.Add((plain, a));
            }
            return list.Where(c => c.Item1.Length > 0 && c.Item2.Length > 0).ToList();
        }

        // a list of artists, split ("A, B & C feat. D")
        static List<string> Artists(string a) =>
            Regex.Split(a ?? "", @"\s*(?:[,;&/]|\s(?:feat\.?|ft\.?|with|x)\s)\s*", RegexOptions.IgnoreCase).Select(x => x.Trim(' ', '"', '\'')).Where(x => Plain(x).Length > 0).ToList();

        // the same artist(s): one name inside the other, or any one artist of either list named in the other
        static bool SameArtist(string theirs, string ours)
        {
            string t = Plain(theirs), o = Plain(ours);
            if (t.Length == 0 || o.Length == 0) return false;
            if (t.Contains(o) || o.Contains(t)) return true;
            return Artists(ours).Any(x => Plain(x).Length > 2 && t.Contains(Plain(x))) || Artists(theirs).Any(x => Plain(x).Length > 2 && o.Contains(Plain(x)));
        }

        public static string Plain(string s)
        {
            var b = new StringBuilder();
            foreach (char c in (s ?? "").ToLowerInvariant().Normalize(NormalizationForm.FormKD)) if (char.IsLetterOrDigit(c)) b.Append(c);
            return b.ToString();
        }

        static async Task<object> Ask(string url)
        {
            var res = await http.GetAsync(url);
            if ((int)res.StatusCode == 404) return null;
            res.EnsureSuccessStatusCode();
            return Json.Read(await res.Content.ReadAsStringAsync());
        }

        static string Query(params (string key, string value)[] pairs) =>
            string.Join("&", pairs.Select(p => p.key + "=" + Uri.EscapeDataString(p.value)));

        static List<Dictionary<string, object>> ParseLrc(string text)
        {
            var lines = new List<(double t, string text)>();
            foreach (var row in (text ?? "").Split('\n'))
            {
                var stamps = Regex.Matches(row, @"\[(\d+):(\d+(?:\.\d+)?)\]");
                if (stamps.Count == 0) continue;
                string words = Regex.Replace(row, @"\[[^\]]*\]", "").Trim();
                foreach (Match m in stamps)
                    lines.Add((double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) * 60 + double.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture), words));
            }
            lines.Sort((a, b) => a.t.CompareTo(b.t));
            var result = new List<Dictionary<string, object>>();
            for (int i = 0; i < lines.Count; i++)
            {
                double t = lines[i].t;
                double? next = i + 1 < lines.Count ? lines[i + 1].t : (double?)null;
                var line = new Dictionary<string, object> { ["t"] = t, ["text"] = lines[i].text, ["end"] = next.HasValue ? Math.Max(next.Value, t + 0.2) : t + 8 };
                var parts = lines[i].text.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length > 0)
                {
                    double span = Math.Min(next.HasValue ? Math.Max(0.4, next.Value - t) : 4, Math.Max(1.2, parts.Length * 0.55));
                    double total = parts.Sum(w => w.Length + 1);
                    double at = t;
                    var words = new List<object>();
                    foreach (var w in parts)
                    {
                        double len = span * (w.Length + 1) / total;
                        words.Add(new Dictionary<string, object> { ["t"] = at, ["e"] = at + len, ["text"] = w, ["glue"] = false });
                        at += len;
                    }
                    line["words"] = words;
                }
                result.Add(line);
            }
            return result;
        }

        static Dictionary<string, object> Message(string text) => new Dictionary<string, object> { ["message"] = text };

        public static async Task<Dictionary<string, object>> Find(string title, string artist, double dur)
        {
            string key = artist + "|" + title + "|" + Math.Round(dur);
            if (cache.TryGetValue(key, out var known)) return known;
            var result = Message("No synced lyrics found for this song");
            try
            {
                foreach (var (t, a) in Candidates(title, artist))
                {
                    var q = dur > 0 ? Query(("track_name", t), ("artist_name", a), ("duration", Math.Round(dur).ToString(CultureInfo.InvariantCulture))) : Query(("track_name", t), ("artist_name", a));
                    var hit = await Ask("https://lrclib.net/api/get?" + q) as Dictionary<string, object>;
                    if (hit == null || hit.Str("syncedLyrics").Length == 0)
                    {
                        // a looser search: same title, the artist named somewhere, length within 4 s
                        var found = await Ask("https://lrclib.net/api/search?" + Query(("track_name", t), ("artist_name", a))) as object[];
                        hit = (found ?? new object[0]).OfType<Dictionary<string, object>>().FirstOrDefault(r =>
                            r.Str("syncedLyrics").Length > 0 && Plain(r.Str("trackName")) == Plain(t)
                            && SameArtist(r.Str("artistName"), a)
                            && (!(dur > 0) || r.Num("duration") == 0 || Math.Abs(r.Num("duration") - dur) <= 4));
                    }
                    if (hit != null && hit.Str("syncedLyrics").Length > 0)
                    {
                        var lines = ParseLrc(hit.Str("syncedLyrics"));
                        if (lines.Count > 0)
                        {
                            result = new Dictionary<string, object> { ["synced"] = true, ["lines"] = lines, ["credit"] = "Lyrics from LRCLIB" };
                            // the song's proper name, to show instead of the player's ("brakence - body (official audio)")
                            if (hit.Str("trackName").Length > 0 && hit.Str("artistName").Length > 0)
                            {
                                result["name"] = hit.Str("trackName");
                                result["by"] = hit.Str("artistName");
                            }
                            break;
                        }
                    }
                    if (hit != null && hit.Flag("instrumental")) { result = Message("Instrumental"); break; }
                }
            }
            catch (Exception)
            {
                return Message("Couldn't reach LRCLIB to look for lyrics"); // not remembered: tried again next time
            }
            cache[key] = result;
            if (cache.Count > 200) cache.Remove(cache.Keys.First());
            return result;
        }
    }
}
